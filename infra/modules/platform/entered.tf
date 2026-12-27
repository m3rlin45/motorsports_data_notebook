# #438 F9. Never put a team UUID in infrastructure or state. The hourly runner
# creates the log, typed views and team dataset if the first recording hasn't.
resource "google_project_iam_custom_role" "entered_append" {
  count = local.raw_store_enabled ? 1 : 0

  project     = var.project_id
  role_id     = "enteredAppend"
  title       = "Stream engineering rows"
  permissions = ["bigquery.tables.get", "bigquery.tables.updateData"]
  depends_on  = [google_project_service.imports]
}

resource "google_project_iam_member" "server_streams" {
  count = local.raw_store_enabled ? 1 : 0

  project = var.project_id
  role    = google_project_iam_custom_role.entered_append[0].name
  member  = "serviceAccount:${google_service_account.server.email}"
  condition {
    title      = "entered_log_only"
    expression = "resource.type == 'bigquery.googleapis.com/Table' && resource.name.startsWith('projects/${var.project_id}/datasets/team_') && resource.name.endsWith('/tables/entered_rows')"
  }
}

# Streaming needs dataset and destination metadata as well as append.
# Keep the dataset lookup separate so no table inherits the write permission.
resource "google_project_iam_custom_role" "entered_dataset_lookup" {
  count = local.raw_store_enabled ? 1 : 0

  project     = var.project_id
  role_id     = "enteredDatasetLookup"
  title       = "Look up engineering datasets"
  permissions = ["bigquery.datasets.get"]
  depends_on  = [google_project_service.imports]
}

resource "google_project_iam_member" "server_checks_dataset" {
  count = local.raw_store_enabled ? 1 : 0

  project = var.project_id
  role    = google_project_iam_custom_role.entered_dataset_lookup[0].name
  member  = "serviceAccount:${google_service_account.server.email}"
  condition {
    title      = "team_dataset_metadata_only"
    expression = "resource.type == 'bigquery.googleapis.com/Dataset' && resource.name.startsWith('projects/${var.project_id}/datasets/team_')"
  }
}

resource "google_project_iam_member" "jobs_query" {
  count = local.raw_store_enabled ? 1 : 0

  project    = var.project_id
  role       = "roles/bigquery.user"
  member     = "serviceAccount:${google_service_account.jobrunner[0].email}"
  depends_on = [google_project_service.imports]
}

# The first dataset may be made by either writer. The job never needs to
# download samples. The worker needs to keep making its file views as before.
resource "google_project_iam_custom_role" "entered_repair" {
  count = local.raw_store_enabled ? 1 : 0

  project     = var.project_id
  role_id     = "enteredRepair"
  title       = "Check and provision entered data"
  permissions = ["bigquery.datasets.get", "bigquery.tables.create", "bigquery.tables.get", "bigquery.tables.update"]
  depends_on  = [google_project_service.imports]
}

resource "google_project_iam_member" "jobs_repair" {
  count = local.raw_store_enabled ? 1 : 0

  project = var.project_id
  role    = google_project_iam_custom_role.entered_repair[0].name
  member  = "serviceAccount:${google_service_account.jobrunner[0].email}"
  condition {
    title      = "team_datasets_only"
    expression = "resource.name.startsWith('projects/${var.project_id}/datasets/team_')"
  }
}

resource "google_project_iam_custom_role" "entered_compare" {
  count = local.raw_store_enabled ? 1 : 0

  project     = var.project_id
  role_id     = "enteredCompare"
  title       = "Read and repair entered log versions"
  permissions = ["bigquery.tables.getData", "bigquery.tables.updateData"]
  depends_on  = [google_project_service.imports]
}

resource "google_project_iam_member" "jobs_see_log" {
  count = local.raw_store_enabled ? 1 : 0

  project = var.project_id
  role    = google_project_iam_custom_role.entered_compare[0].name
  member  = "serviceAccount:${google_service_account.jobrunner[0].email}"
  condition {
    title      = "entered_log_only"
    expression = "resource.type == 'bigquery.googleapis.com/Table' && resource.name.startsWith('projects/${var.project_id}/datasets/team_') && resource.name.endsWith('/tables/entered_rows')"
  }
}

resource "google_project_iam_member" "worker_uses_team_dataset" {
  count = local.raw_store_enabled ? 1 : 0

  project = var.project_id
  role    = google_project_iam_custom_role.entered_repair[0].name
  member  = "serviceAccount:${google_service_account.worker[0].email}"
  condition {
    title      = "team_datasets_only"
    expression = "resource.name.startsWith('projects/${var.project_id}/datasets/team_')"
  }
}

resource "google_project_iam_member" "worker_reads_inputs" {
  count = local.raw_store_enabled ? 1 : 0

  project = var.project_id
  role    = "roles/bigquery.dataViewer"
  member  = "serviceAccount:${google_service_account.worker[0].email}"
  condition {
    title      = "sample_tables_only"
    expression = "resource.type == 'bigquery.googleapis.com/Table' && resource.name.startsWith('projects/${var.project_id}/datasets/team_') && resource.name.extract('/tables/{table}') in ['sample_file', 'lap_file', 'recording', 'structure']"
  }
}

# BigQuery validates the job's read access to each view used in the window
# definition. Keep this list in sync with EnteredCopy.StintWindows. Use exact
# table names: recording_* also includes imported recording metadata.
locals {
  entered_window_inputs = [
    "car", "channel_profile_version", "event", "logger", "pit_approval", "pit_fragment",
    "pit_period", "pit_review", "recording_clock_correction", "recording_mapping",
    "session", "setup_version", "stint", "stint_logger",
  ]
}

resource "google_project_iam_custom_role" "entered_window_input" {
  count = local.raw_store_enabled ? 1 : 0

  project     = var.project_id
  role_id     = "enteredWindowInput"
  title       = "Resolve accepted stint windows"
  permissions = ["bigquery.tables.getData"]
  depends_on  = [google_project_service.imports]
}

resource "google_project_iam_member" "jobs_read_window_inputs" {
  count = local.raw_store_enabled ? 1 : 0

  project = var.project_id
  role    = google_project_iam_custom_role.entered_window_input[0].name
  member  = "serviceAccount:${google_service_account.jobrunner[0].email}"
  condition {
    title      = "entered_window_dependencies_only"
    expression = "resource.type == 'bigquery.googleapis.com/Table' && resource.name.startsWith('projects/${var.project_id}/datasets/team_') && resource.name.extract('/tables/{table}') in ${jsonencode(local.entered_window_inputs)}"
  }
}

# #437. BigLake reads both files. The schedule gets only the typed lap files.
locals {
  telemetry = local.raw_store_enabled && var.environment == "staging"
  telemetry_views = [
    "recordings", "laps", "verdicts", "catalog", "stints", "pit_events", "crossings",
    "setups", "measurements", "conditions", "circuits", "samples_raw", "samples", "lap_figures", "corner_figures",
  ]
}

resource "google_project_iam_custom_role" "lap_read" {
  count = local.telemetry ? 1 : 0

  project     = var.project_id
  role_id     = "readLoggerLaps"
  title       = "Read a recording's lap times"
  permissions = ["storage.objects.get"]
}

resource "google_storage_bucket_iam_member" "server_laps" {
  count = local.telemetry ? 1 : 0

  bucket = google_storage_bucket.samples[0].name
  role   = google_project_iam_custom_role.lap_read[0].id
  member = "serviceAccount:${google_service_account.server.email}"
  condition {
    title      = "logger_laps_only"
    expression = "resource.type == 'storage.googleapis.com/Object' && resource.name.extract('/objects/t/{team}/parsed/laps/recording_id=') != '' && resource.name.endsWith('/laps.parquet')"
  }
}

resource "google_project_iam_custom_role" "telemetry_job" {
  count = local.telemetry ? 1 : 0

  project     = var.project_id
  role_id     = "telemetryQuery"
  title       = "Run telemetry selections"
  permissions = ["bigquery.jobs.create"]
  depends_on  = [google_project_service.imports]
}

resource "google_project_iam_member" "server_queries" {
  count = local.telemetry ? 1 : 0

  project = var.project_id
  role    = google_project_iam_custom_role.telemetry_job[0].name
  member  = "serviceAccount:${google_service_account.server.email}"
}

resource "google_project_iam_custom_role" "telemetry_read" {
  count = local.telemetry ? 1 : 0

  project     = var.project_id
  role_id     = "telemetryRead"
  title       = "Read authorized telemetry views"
  permissions = ["bigquery.tables.get", "bigquery.tables.getData"]
  depends_on  = [google_project_service.imports]
}

resource "google_project_iam_member" "server_telemetry" {
  count = local.telemetry ? 1 : 0

  project = var.project_id
  role    = google_project_iam_custom_role.telemetry_read[0].name
  member  = "serviceAccount:${google_service_account.server.email}"
  condition {
    title      = "telemetry_views_only"
    expression = "resource.type == 'bigquery.googleapis.com/Table' && resource.name.startsWith('projects/${var.project_id}/datasets/telemetry_') && resource.name.extract('/tables/{table}') in ${jsonencode(local.telemetry_views)}"
  }
}

resource "google_project_service" "bigquery_connection" {
  count = local.telemetry ? 1 : 0

  project            = var.project_id
  service            = "bigqueryconnection.googleapis.com"
  disable_on_destroy = false
}

resource "google_bigquery_connection" "telemetry" {
  count = local.telemetry ? 1 : 0

  project       = var.project_id
  location      = var.region
  connection_id = "telemetry"
  cloud_resource {}
  depends_on = [google_project_service.bigquery_connection, google_project_service.imports]
}

resource "google_storage_bucket_iam_member" "connection_reads_samples" {
  count = local.telemetry ? 1 : 0

  bucket = google_storage_bucket.samples[0].name
  role   = "roles/storage.objectViewer"
  member = "serviceAccount:${google_bigquery_connection.telemetry[0].cloud_resource[0].service_account_id}"
}

resource "google_project_iam_custom_role" "delegate_samples" {
  count = local.telemetry ? 1 : 0

  project     = var.project_id
  role_id     = "delegateSamples"
  title       = "Delegate sample reads to BigLake"
  permissions = ["bigquery.connections.delegate", "bigquery.connections.use"]
  depends_on  = [google_project_service.bigquery_connection]
}

resource "google_bigquery_connection_iam_member" "worker_delegates" {
  count = local.telemetry ? 1 : 0

  project       = var.project_id
  location      = var.region
  connection_id = google_bigquery_connection.telemetry[0].connection_id
  role          = google_project_iam_custom_role.delegate_samples[0].name
  member        = "serviceAccount:${google_service_account.worker[0].email}"
}

# The worker owns the telemetry dataset it creates. The job runner may own
# the source dataset, so grant the worker the ACL patch there explicitly.
# Include getIamPolicy and setIamPolicy for fine-grained dataset ACLs.
resource "google_project_iam_custom_role" "authorize_telemetry" {
  count = local.telemetry ? 1 : 0

  project     = var.project_id
  role_id     = "authorizeTelemetry"
  title       = "Authorize telemetry views on team datasets"
  permissions = ["bigquery.datasets.update", "bigquery.datasets.getIamPolicy", "bigquery.datasets.setIamPolicy"]
  depends_on  = [google_project_service.imports]
}

resource "google_project_iam_member" "worker_builds_views" {
  count = local.telemetry ? 1 : 0

  project = var.project_id
  role    = google_project_iam_custom_role.entered_repair[0].name
  member  = "serviceAccount:${google_service_account.worker[0].email}"
  condition {
    title      = "telemetry_datasets_only"
    expression = "resource.name.startsWith('projects/${var.project_id}/datasets/telemetry_')"
  }
}

resource "google_project_iam_member" "worker_authorizes" {
  count = local.telemetry ? 1 : 0

  project = var.project_id
  role    = google_project_iam_custom_role.authorize_telemetry[0].name
  member  = "serviceAccount:${google_service_account.worker[0].email}"
  condition {
    title      = "source_datasets_only"
    expression = "resource.type == 'bigquery.googleapis.com/Dataset' && resource.name.startsWith('projects/${var.project_id}/datasets/team_')"
  }
}
