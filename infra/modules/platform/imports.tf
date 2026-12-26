# From a stored file to its Parquet in the team's dataset (#437 E1), with the raw store (raw.tf).
#
#   the server, on a stored file --\
#   the hourly job, on one overdue --> the queue "imports" --as importer--> the worker --as worker--> the parser
#
# The worker is the program that reads the main database, signs a link to one original, and writes the samples
# bucket and BigQuery. The parser reads bytes nobody vouches for: its account may do nothing at all, and the
# link is all it is given. Neither service answers a caller that Cloud Run does not know.
locals {
  # What each program is told. Empty where imports are off.
  import_settings = local.raw_store_enabled ? {
    server = { INFERNO_IMPORTS = google_cloud_tasks_queue.imports[0].id, INFERNO_ENTERED_PROJECT = var.project_id }
    jobs   = { INFERNO_IMPORTS = google_cloud_tasks_queue.imports[0].id, INFERNO_ENTERED_PROJECT = var.project_id }
    worker = merge({
      INFERNO_PARSER     = google_cloud_run_v2_service.parser[0].uri
      INFERNO_PROJECT    = var.project_id
      INFERNO_RAW_BUCKET = google_storage_bucket.raw[0].name
      INFERNO_SAMPLES    = google_storage_bucket.samples[0].name
      }, local.telemetry ? {
      INFERNO_TELEMETRY_CONNECTION = "${var.project_id}.${var.region}.${google_bigquery_connection.telemetry[0].connection_id}"
    } : {})
  } : {}
}

resource "google_project_service" "imports" {
  for_each = toset(local.raw_store_enabled ? ["bigquery.googleapis.com", "cloudtasks.googleapis.com"] : [])

  project = var.project_id
  service = each.value

  disable_on_destroy = false
}

resource "google_service_account" "parser" {
  count = local.raw_store_enabled ? 1 : 0

  project      = var.project_id
  account_id   = "parser"
  display_name = "The parser (no roles, ever)"
}

resource "google_service_account" "importer" {
  count = local.raw_store_enabled ? 1 : 0

  project      = var.project_id
  account_id   = "importer"
  display_name = "The import queue: calls the import worker (no other role)"
}

resource "google_cloud_run_v2_service" "parser" {
  count = local.raw_store_enabled ? 1 : 0

  project  = var.project_id
  location = var.region
  name     = "parser"

  ingress              = "INGRESS_TRAFFIC_ALL"
  invoker_iam_disabled = false
  deletion_protection  = false

  template {
    service_account                  = google_service_account.parser[0].email
    execution_environment            = "EXECUTION_ENVIRONMENT_GEN2"
    max_instance_request_concurrency = 1
    timeout                          = "300s"

    scaling {
      min_instance_count = 0
      max_instance_count = 10
    }

    containers {
      image = "us-docker.pkg.dev/cloudrun/container/hello"

      resources {
        limits = {
          cpu    = "2"
          memory = "4Gi"
        }
        cpu_idle          = true
        startup_cpu_boost = true
      }
    }
  }

  lifecycle {
    ignore_changes = [
      client,
      client_version,
      template[0].containers[0].args,
      template[0].containers[0].env,
      template[0].containers[0].image,
      template[0].labels,
      template[0].revision,
      traffic,
    ]
  }

  depends_on = [google_project_service.api]
}

# One instance: it waits on others for most of a file, and its pool of one connection is counted
# (cloud/Data/ConnectionBudget.cs). It holds up to 128 MB for each of ten files.
resource "google_cloud_run_v2_service" "worker" {
  count = local.raw_store_enabled ? 1 : 0

  project  = var.project_id
  location = var.region
  name     = "worker"

  ingress              = "INGRESS_TRAFFIC_ALL"
  invoker_iam_disabled = false
  deletion_protection  = false

  template {
    service_account                  = google_service_account.worker[0].email
    max_instance_request_concurrency = 12
    timeout                          = "900s"

    scaling {
      min_instance_count = 0
      max_instance_count = 1
    }

    containers {
      image = "us-docker.pkg.dev/cloudrun/container/hello"

      resources {
        limits = {
          cpu    = "1"
          memory = "4Gi"
        }
        cpu_idle          = true
        startup_cpu_boost = true
      }
    }
  }

  lifecycle {
    ignore_changes = [
      client,
      client_version,
      template[0].containers[0].args,
      template[0].containers[0].env,
      template[0].containers[0].image,
      template[0].containers[0].volume_mounts,
      template[0].labels,
      template[0].revision,
      template[0].volumes,
      traffic,
    ]
  }

  depends_on = [google_project_service.api]
}

resource "google_cloud_run_v2_service_iam_member" "worker_calls_parser" {
  count = local.raw_store_enabled ? 1 : 0

  project  = var.project_id
  location = var.region
  name     = google_cloud_run_v2_service.parser[0].name
  role     = "roles/run.invoker"
  member   = "serviceAccount:${google_service_account.worker[0].email}"
}

resource "google_cloud_run_v2_service_iam_member" "importer_calls_worker" {
  count = local.raw_store_enabled ? 1 : 0

  project  = var.project_id
  location = var.region
  name     = google_cloud_run_v2_service.worker[0].name
  role     = "roles/run.invoker"
  member   = "serviceAccount:${google_service_account.importer[0].email}"
}

# The queue says where its tasks go and as whom, over whatever a task says: who may add one can start
# an import and nothing else. Cloud Tasks also wants whoever adds one to have the right to act as the
# queue's account (found in staging, 2026-12-25), which can itself only call the worker.
resource "google_cloud_tasks_queue" "imports" {
  count = local.raw_store_enabled ? 1 : 0

  project  = var.project_id
  location = var.region
  name     = "imports"

  rate_limits {
    max_concurrent_dispatches = 10
  }

  retry_config {
    max_attempts = 3
    min_backoff  = "10s"
    max_backoff  = "300s"
  }

  http_target {
    http_method = "POST"

    uri_override {
      scheme                    = "HTTPS"
      host                      = trimprefix(google_cloud_run_v2_service.worker[0].uri, "https://")
      uri_override_enforce_mode = "ALWAYS"

      path_override {
        path = "/import"
      }
    }

    oidc_token {
      service_account_email = google_service_account.importer[0].email
      audience              = google_cloud_run_v2_service.worker[0].uri
    }
  }

  depends_on = [
    google_project_service.imports,
    google_cloud_run_v2_service_iam_member.importer_calls_worker,
  ]
}

resource "google_cloud_tasks_queue_iam_member" "adds_imports" {
  for_each = local.raw_store_enabled ? {
    server = google_service_account.server.email
    jobs   = google_service_account.jobrunner[0].email
  } : {}

  project  = var.project_id
  location = var.region
  name     = google_cloud_tasks_queue.imports[0].name
  role     = "roles/cloudtasks.enqueuer"
  member   = "serviceAccount:${each.value}"
}

resource "google_service_account_iam_member" "acts_as_importer" {
  for_each = local.raw_store_enabled ? {
    server = google_service_account.server.email
    jobs   = google_service_account.jobrunner[0].email
  } : {}

  service_account_id = "projects/${var.project_id}/serviceAccounts/${google_service_account.importer[0].email}"
  role               = "roles/iam.serviceAccountUser"
  member             = "serviceAccount:${each.value}"
}

# The recordings, as Parquet that BigQuery reads in place. Any of it can be made again from the originals, so
# nothing deleted is kept.
resource "google_storage_bucket" "samples" {
  count = local.raw_store_enabled ? 1 : 0

  project  = var.project_id
  name     = "${var.project_id}-samples"
  location = var.region

  uniform_bucket_level_access = true
  public_access_prevention    = "enforced"
  force_destroy               = false

  soft_delete_policy {
    retention_duration_seconds = 0
  }

  # What the worker stored only to have BigQuery check it (cloud/Worker/Warehouse.cs).
  lifecycle_rule {
    action {
      type = "Delete"
    }
    condition {
      age            = 1
      matches_suffix = [".unchecked"]
    }
  }
}

# The worker's rights: to read an original by its name, which its links carry; to add to the samples, read
# them and remove those of a deleted file (#1117), never to replace one; to run queries, and to own the datasets it makes; and to sign as itself.
resource "google_storage_bucket_iam_member" "worker_reads_raw" {
  count = local.raw_store_enabled ? 1 : 0

  bucket = google_storage_bucket.raw[0].name
  role   = "roles/storage.legacyObjectReader"
  member = "serviceAccount:${google_service_account.worker[0].email}"
}

resource "google_storage_bucket_iam_member" "worker_keeps_samples" {
  for_each = toset(local.raw_store_enabled ? ["roles/storage.objectCreator", "roles/storage.objectViewer"] : [])

  bucket = google_storage_bucket.samples[0].name
  role   = each.value
  member = "serviceAccount:${google_service_account.worker[0].email}"
}

resource "google_storage_bucket_iam_member" "worker_removes_samples" {
  count = local.raw_store_enabled ? 1 : 0

  bucket = google_storage_bucket.samples[0].name
  role   = google_project_iam_custom_role.raw_cleanup[0].id
  member = "serviceAccount:${google_service_account.worker[0].email}"
}

resource "google_project_iam_member" "worker_queries" {
  count = local.raw_store_enabled ? 1 : 0

  project = var.project_id
  role    = "roles/bigquery.user"
  member  = "serviceAccount:${google_service_account.worker[0].email}"
}

resource "google_service_account_iam_member" "worker_signs_as_itself" {
  count = local.raw_store_enabled ? 1 : 0

  service_account_id = "projects/${var.project_id}/serviceAccounts/${google_service_account.worker[0].email}"
  role               = "roles/iam.serviceAccountTokenCreator"
  member             = "serviceAccount:${google_service_account.worker[0].email}"
}
