# The first upload store (#436 D1). Storage's API is already on for the state bucket.
# Provision it in staging ahead of enabling real uploads in the server's settings.
locals {
  raw_store_enabled = var.identity && var.environment == "staging"
}

resource "google_storage_bucket" "raw_access_log" {
  count = local.raw_store_enabled ? 1 : 0

  project  = var.project_id
  name     = "${var.project_id}-raw-access-log"
  location = var.region

  uniform_bucket_level_access = true
  public_access_prevention    = "enforced"
  force_destroy               = false

  # Access logs are kept for 30 days (#433, ruling 33). They are operational logs,
  # so they do not have the raw originals' additional soft-delete window.
  soft_delete_policy {
    retention_duration_seconds = 0
  }

  lifecycle_rule {
    action {
      type = "Delete"
    }
    condition {
      age = 30
    }
  }
}

resource "google_storage_bucket_iam_member" "storage_writes_raw_access_log" {
  count = local.raw_store_enabled ? 1 : 0

  bucket = google_storage_bucket.raw_access_log[0].name
  role   = "roles/storage.objectCreator"
  member = "group:cloud-storage-analytics@google.com"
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

  # The browser only sends and probes chunks with PUT. The JSON API used by the server
  # and browser uses its own CORS responses; this configuration restricts the XML API.
  cors {
    origin          = ["https://staging.inferno.racing"]
    method          = ["PUT"]
    response_header = ["Content-Type", "Content-Range", "Range"]
    max_age_seconds = 3600
  }

  logging {
    log_bucket        = google_storage_bucket.raw_access_log[0].name
    log_object_prefix = "raw"
  }

  depends_on = [google_storage_bucket_iam_member.storage_writes_raw_access_log]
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
