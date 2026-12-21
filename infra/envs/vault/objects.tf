locals {
  # Match the history kept by the production buckets. The ledger outlives every
  # restorable backup, including any backup retained during the migration.
  keep_days = {
    ledger       = 365
    operator-log = 180
    rehearsals   = 365
  }
  copied_buckets = toset(["ledger", "operator-log"])
}

resource "google_storage_bucket" "copies" {
  for_each = local.keep_days

  project  = local.project_id
  name     = "${local.project_id}-${each.key}"
  location = local.region

  uniform_bucket_level_access = true
  public_access_prevention    = "enforced"
  force_destroy               = false

  retention_policy {
    retention_period = each.value * 86400
    is_locked        = var.lock_object_retention
  }

  lifecycle_rule {
    action {
      type = "Delete"
    }
    condition {
      age = each.value + 1
    }
  }

  lifecycle {
    prevent_destroy = true
  }
}

# A committed security mutation requires independent durable evidence. The sign-in
# program can write directly to the ledger and operator log. Its production identity
# has no read, overwrite, delete, bucket or project permissions in the vault.
resource "google_storage_bucket_iam_member" "signin_creates" {
  for_each = local.copied_buckets

  bucket = google_storage_bucket.copies[each.key].name
  role   = "roles/storage.objectCreator"
  member = "serviceAccount:signin@${local.source_id}.iam.gserviceaccount.com"
}

data "google_storage_transfer_project_service_account" "vault" {
  project    = local.project_id
  depends_on = [google_project_service.api]
}

# The pull job belongs to the vault. The production owner separately permits this
# identity to list and read the corresponding source buckets; see README.md.
locals {
  transfer_destination_roles = [
    "roles/storage.legacyBucketReader", # bucket metadata
    "roles/storage.objectViewer",       # compare existing objects
    "roles/storage.objectCreator",      # create missing objects
  ]
}

resource "google_storage_bucket_iam_member" "transfer_destination" {
  for_each = {
    for pair in setproduct(local.copied_buckets, local.transfer_destination_roles) :
    "${pair[0]} ${pair[1]}" => { bucket = pair[0], role = pair[1] }
  }

  bucket = google_storage_bucket.copies[each.value.bucket].name
  role   = each.value.role
  member = data.google_storage_transfer_project_service_account.vault.member
}

resource "google_storage_transfer_job" "pull" {
  for_each = var.enable_transfers ? local.copied_buckets : toset([])

  project     = local.project_id
  description = "Hourly production ${each.key} copy"
  status      = "ENABLED"

  transfer_spec {
    gcs_data_source {
      bucket_name = "${local.source_id}-${each.key}"
    }
    gcs_data_sink {
      bucket_name = google_storage_bucket.copies[each.key].name
      # A primary mirror or an old object can be useful for investigation, but must never
      # appear in the independent security/ prefix used to establish intent and commit.
      path = each.key == "ledger" ? "archive/" : ""
    }
    transfer_options {
      overwrite_when                            = "NEVER"
      delete_objects_unique_in_sink             = false
      delete_objects_from_source_after_transfer = false
    }
  }

  schedule {
    # A past start date is valid and starts at the next day boundary. Run the first
    # transfer manually at setup to seed the copy without waiting for that boundary.
    schedule_start_date {
      year  = 2026
      month = 12
      day   = 21
    }
    repeat_interval = "3600s"
  }

  logging_config {
    log_actions       = ["FIND", "COPY"]
    log_action_states = ["FAILED"]
  }

  deletion_policy = "PREVENT"

  depends_on = [google_storage_bucket_iam_member.transfer_destination]
}
