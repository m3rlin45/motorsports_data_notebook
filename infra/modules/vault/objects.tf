locals {
  # The ledger window exceeds the oldest restorable copy (28 days) by two weeks.
  # Staging uses the same expiry window and allows deletion after one day for probes.
  ledger_days = 42
  keep_days = merge(
    { ledger = local.ledger_days },
    var.staging ? {} : { rehearsals = 365 }
  )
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
    retention_period = (var.staging ? 1 : each.value) * 86400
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

  depends_on = [google_project_service.api]
}

# A committed security mutation requires independent durable evidence. Sign-in can create
# ledger objects directly. Its identity has no read, overwrite, delete or project permissions.
resource "google_storage_bucket_iam_member" "signin_creates" {
  bucket = google_storage_bucket.copies["ledger"].name
  role   = "roles/storage.objectCreator"
  member = "serviceAccount:signin@${local.source_id}.iam.gserviceaccount.com"
}
