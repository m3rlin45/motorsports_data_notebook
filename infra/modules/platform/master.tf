# The master tool (#434 B9; slice 8): the operator's service, behind production's switch like the
# rest of what #434 adds (var.identity; sign_in.tf). With the switch off none of it is in the plan.
#
#   the operator's browser --Google sign-in--> Identity-Aware Proxy --as IAP's agent--> Cloud Run "master"
#
# IAP is on the service itself, with no load balancer, at no charge (generally available since
# 2026-03-13). The operator reaches the tool at its own run.app address. The IAP grant on that
# service is the person's operator authorization. The owner makes human grants using
# infra/bootstrap/master_access.sh. The pipeline's IAP grant is for service checks; on staging, where
# the tool admits service accounts (#976; test_operator.tf), it makes the pipeline an operator too.
#
# The service signs in to the database as itself (database.tf's list of programs; the role
# master_role, cloud/Schema/Roles.cs). The deploy step gives it Cloud Run's database socket.

resource "google_project_service" "iap" {
  count = var.identity ? 1 : 0

  project = var.project_id
  service = "iap.googleapis.com"

  disable_on_destroy = false
}

resource "google_project_service_identity" "iap" {
  provider = google-beta
  count    = var.identity ? 1 : 0

  project = var.project_id
  service = "iap.googleapis.com"

  depends_on = [google_project_service.iap]
}

resource "time_sleep" "iap_identity_settles" {
  count = var.identity ? 1 : 0

  create_duration = "60s"

  depends_on = [google_project_service_identity.iap]
}

data "google_project" "master" {
  count = var.identity ? 1 : 0

  project_id = var.project_id
}

resource "google_service_account" "master" {
  count = var.identity ? 1 : 0

  project      = var.project_id
  account_id   = "master"
  display_name = "The master tool"
}

resource "google_cloud_run_v2_service" "master" {
  count = var.identity ? 1 : 0

  project  = var.project_id
  location = var.region
  name     = "master"

  # Reached from anywhere, through IAP alone: IAP is on, and the invoker check stays on, so that a
  # request that does not come through IAP's agent is refused by Cloud Run as well. The run.app
  # address is the tool's only one (no Hosting site, no load balancer).
  ingress              = "INGRESS_TRAFFIC_ALL"
  iap_enabled          = true
  invoker_iam_disabled = false

  deletion_protection = false

  template {
    service_account = google_service_account.master[0].email

    scaling {
      min_instance_count = 0
      max_instance_count = 1
    }

    containers {
      image = "us-docker.pkg.dev/cloudrun/container/hello"

      resources {
        limits = {
          cpu    = "1"
          memory = "512Mi"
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

  depends_on = [google_project_service.api, google_project_service.iap]
}

resource "google_cloud_run_v2_service_iam_member" "iap_invokes_master" {
  count = var.identity ? 1 : 0

  project  = var.project_id
  location = var.region
  name     = google_cloud_run_v2_service.master[0].name
  role     = "roles/run.invoker"
  member   = google_project_service_identity.iap[0].member

  depends_on = [time_sleep.iap_identity_settles]
}

resource "google_iap_web_cloud_run_service_iam_member" "pipeline_through_iap" {
  count = var.identity ? 1 : 0

  project                = data.google_project.master[0].number
  location               = var.region
  cloud_run_service_name = google_cloud_run_v2_service.master[0].name
  role                   = "roles/iap.httpsResourceAccessor"
  member                 = "serviceAccount:${local.pipeline}"
}

resource "google_service_account_iam_member" "pipeline_signs_as_itself" {
  count = var.identity ? 1 : 0

  service_account_id = "projects/${var.project_id}/serviceAccounts/${local.pipeline}"
  role               = "roles/iam.serviceAccountTokenCreator"
  member             = "serviceAccount:${local.pipeline}"
}

resource "google_cloud_run_v2_job_iam_member" "master_starts_operator_action" {
  count = var.identity ? 1 : 0

  project  = var.project_id
  location = var.region
  name     = google_cloud_run_v2_job.command["operator-action"].name
  role     = "roles/run.invoker"
  member   = "serviceAccount:${google_service_account.master[0].email}"
}

locals {
  service_settings = {
    for program, settings in local.program_settings : program => merge(
      settings,
      contains(["server", "signin"], program) ? local.raw_upload_settings : {},
      program == "master" ? { OPERATOR_ACTION_JOB = "projects/${var.project_id}/locations/${var.region}/jobs/operator-action" } : {},
    )
  }

  pipeline = "pipeline@${var.project_id}.iam.gserviceaccount.com"
}
