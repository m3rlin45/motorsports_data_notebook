# The ledger (#434 B8, K8), behind production's switch like the rest of what #434 adds
# (var.identity): a bucket that keeps, for a year, what was deleted for good and when, so that
# after the database is restored from a backup the deletions made since are made again. Its
# entries hold ids and times, never a name or an address. The sign-in service creates immutable entries
# and its scheduled drain retries committed rows. The runtime may create objects only.
#
# Storage's API is on in every project: the bootstrap turns it on, for the state bucket.

locals {
  ledger_keep_days = 365
}

resource "google_storage_bucket" "ledger" {
  count = var.identity ? 1 : 0

  project  = var.project_id
  name     = "${var.project_id}-ledger"
  location = var.region

  uniform_bucket_level_access = true
  public_access_prevention    = "enforced"

  force_destroy = false

  # Every object is kept local.ledger_keep_days from when it was written: until then Storage refuses to delete
  # or replace it, and the bucket cannot be deleted while it holds one. The ledger has to outlive
  # every copy of the database that can be restored, and a backup that holds a purged thing is
  # gone 30 days after the purge (#434 B8; #443's vault keeps 14 locked days, the copy off Google
  # Cloud 28): a year is well past that. Raise it before any copy is kept longer. Not longer than
  # needed either: the entries are ids of deleted accounts and removed people.
  #
  # Left unlocked: while it is, the pipeline and the owner's login can take the policy away and
  # delete entries. Both environments leave retention unlocked (infra/README.md, "The ledger").
  retention_policy {
    retention_period = local.ledger_keep_days * 24 * 60 * 60 # in seconds
    is_locked        = false
  }

  lifecycle_rule {
    action {
      type = "Delete"
    }
    condition {
      age = local.ledger_keep_days + 1
    }
  }

}

# Sign-in mutations and the retry job use create-only uploads.
resource "google_storage_bucket_iam_member" "sign_in_writes_ledger" {
  count = var.identity ? 1 : 0

  bucket = google_storage_bucket.ledger[0].name
  role   = "roles/storage.objectCreator"
  member = "serviceAccount:${google_service_account.sign_in[0].email}"
}

locals {
  ledger_settings = var.identity ? merge(
    { INFERNO_SECURITY_LEDGER = google_storage_bucket.ledger[0].name },
    var.recovery_vault_ledger == "" ? {} : {
      INFERNO_VAULT_LEDGER       = var.recovery_vault_ledger
      INFERNO_VAULT_OPERATOR_LOG = var.recovery_vault_operator_log
    }
  ) : {}
}

resource "google_cloud_run_v2_job_iam_member" "scheduler_starts_ledger" {
  count = var.identity ? 1 : 0

  project  = var.project_id
  location = var.region
  name     = google_cloud_run_v2_job.command["security-ledger"].name
  role     = "roles/run.invoker"
  member   = google_service_account.jobs_scheduler[0].member
}

resource "google_cloud_scheduler_job" "security_ledger" {
  count = var.identity ? 1 : 0

  project     = var.project_id
  region      = var.region
  name        = "security-ledger-hourly"
  description = "Retries committed security ledger entries."
  schedule    = "17 * * * *"
  time_zone   = "Asia/Tokyo"

  http_target {
    http_method = "POST"
    uri         = "https://run.googleapis.com/v2/projects/${var.project_id}/locations/${var.region}/jobs/${google_cloud_run_v2_job.command["security-ledger"].name}:run"

    oauth_token {
      service_account_email = google_service_account.jobs_scheduler[0].email
      scope                 = "https://www.googleapis.com/auth/cloud-platform"
    }
  }

  depends_on = [
    google_project_service.scheduler,
    time_sleep.scheduler_identity_settles,
    google_cloud_run_v2_job_iam_member.scheduler_starts_ledger,
  ]
}
