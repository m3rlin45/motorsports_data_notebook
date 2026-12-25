# The uploaded files, as production's hourly copy leaves them (#1121). Production's transfer agent may write and delete
# here, which is the one way in (#443 K7), so what it deletes or replaces can be brought back for 14 days. That is also how
# long a purged file lasts here. A locked retention would keep a purge from being carried out.
variable "transfer_agent" {
  type        = string
  default     = ""
  description = "The source project's Storage Transfer Service agent. Empty, the vault keeps no copy of the uploaded files."

  validation {
    condition     = var.transfer_agent == "" || can(regex("^project-[0-9]+@storage-transfer-service\\.iam\\.gserviceaccount\\.com$", var.transfer_agent))
    error_message = "Name the source project's Storage Transfer Service agent."
  }
}

resource "google_storage_bucket" "originals" {
  count = var.transfer_agent == "" ? 0 : 1

  project  = local.project_id
  name     = "${local.project_id}-originals"
  location = local.region

  uniform_bucket_level_access = true
  public_access_prevention    = "enforced"
  force_destroy               = false

  soft_delete_policy {
    retention_duration_seconds = 14 * 24 * 60 * 60
  }

  lifecycle {
    prevent_destroy = true
  }

  depends_on = [google_project_service.api]
}

resource "google_storage_bucket_iam_member" "transfer_writes_originals" {
  for_each = var.transfer_agent == "" ? toset([]) : toset(["roles/storage.legacyBucketWriter", "roles/storage.objectViewer"])

  bucket = google_storage_bucket.originals[0].name
  role   = each.value
  member = "serviceAccount:${var.transfer_agent}"
}
