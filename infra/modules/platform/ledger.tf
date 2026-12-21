# The ledger (#434 B8, K8), behind production's switch like the rest of what #434 adds
# (var.identity): a bucket that keeps, for a year, what was deleted for good and when, so that
# after the database is restored from a backup the deletions made since are made again. Its
# entries hold ids and times, never a name or an address. Nothing writes to it yet: the job runner
# is given its own rights on it when it comes, adding an object and reading one, and never
# replacing or deleting one.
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
  # delete entries. Locking cannot be undone, so it is left for production's switch
  # (infra/README.md, "The ledger").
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
