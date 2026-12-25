# The first upload store (#436 D1). Storage's API is already on for the state bucket.
# Uploads, upload helpers and imports come with the identity switch, in both environments.
locals {
  raw_store_enabled = var.identity
  # The web app's own address, which sends the files (cloud/Service/Deployment.cs).
  raw_upload_origin = {
    staging    = "https://staging.inferno.racing"
    production = "https://inferno.racing"
  }[var.environment]
  # The deploy sets it for both the server and sign-in service. An empty value also disables
  # features on a later deployment, since deploy updates the existing environment variables.
  raw_upload_settings = local.raw_store_enabled ? {
    INFERNO_RAW_BUCKET = google_storage_bucket.raw[0].name
  } : {}
}

resource "google_storage_bucket" "raw" {
  count = local.raw_store_enabled ? 1 : 0

  project  = var.project_id
  name     = "${var.project_id}-raw"
  location = var.region

  uniform_bucket_level_access = true
  public_access_prevention    = "enforced"
  force_destroy               = false

  soft_delete_policy {
    retention_duration_seconds = 14 * 24 * 60 * 60
  }

  # Reservations last 24 hours; keep completed incoming bytes through that window.
  # Originals are outside this prefix and never age out.
  lifecycle_rule {
    action {
      type = "Delete"
    }
    condition {
      age            = 2
      matches_prefix = ["incoming/"]
    }
  }

  # The browser only sends and probes chunks with PUT. The JSON API used by the server
  # and browser uses its own CORS responses; this configuration restricts the XML API.
  cors {
    origin          = [local.raw_upload_origin]
    method          = ["PUT"]
    response_header = ["Content-Type", "Content-Range", "Range"]
    max_age_seconds = 3600
  }
}

# The upload server creates incoming objects, reads the verified generation, promotes it
# using rewrite, and may read the original again to recover a lost commit. It cannot
# enumerate, modify, overwrite (which requires delete permission) or delete objects.
resource "google_project_iam_custom_role" "raw_upload" {
  count = local.raw_store_enabled ? 1 : 0

  project     = var.project_id
  role_id     = "rawUpload"
  title       = "Raw upload"
  description = "Create and verify incoming uploads and originals (#436 D1)."
  permissions = ["storage.objects.create", "storage.objects.get"]
}

resource "google_storage_bucket_iam_member" "server_uploads_raw" {
  count = local.raw_store_enabled ? 1 : 0

  bucket = google_storage_bucket.raw[0].name
  role   = google_project_iam_custom_role.raw_upload[0].id
  member = "serviceAccount:${google_service_account.server.email}"
}

# The hourly job lists originals, deletes only checked generations and checks existence
# of stored files. The grant covers this bucket alone and includes no write permission.
resource "google_project_iam_custom_role" "raw_cleanup" {
  count = local.raw_store_enabled ? 1 : 0

  project     = var.project_id
  role_id     = "rawCleanup"
  title       = "Raw cleanup"
  description = "Reconcile raw Cloud Storage objects with the upload catalog (#942)."
  permissions = ["storage.objects.delete", "storage.objects.list"]
}

resource "google_storage_bucket_iam_member" "jobrunner_cleans_raw" {
  count = local.raw_store_enabled ? 1 : 0

  bucket = google_storage_bucket.raw[0].name
  role   = google_project_iam_custom_role.raw_cleanup[0].id
  member = "serviceAccount:${google_service_account.jobrunner[0].email}"
}
