# The ledger (#434 B8, K8), behind production's switch like the rest of what #434 adds
# (var.identity): a bucket that keeps, for a year, what was deleted for good and when, so that
# after the database is restored from a backup the deletions made since are made again. Its
# entries hold ids and times, never a name or an address. The job runner writes a team's entry
# before it purges the team (jobs.tf, jobrunner_writes_ledger): it may add an object and do nothing
# else, never reading, replacing or deleting one. Reading the entries back, to make the deletions
# again after a recovery of the database, is not built yet.
#
# Storage's API is on in every project: the bootstrap turns it on, for the state bucket.

locals {
  # How long each entry is kept, in days: the retention policy and the lifecycle rule below both
  # come from it, so that neither is raised without the other.
  ledger_keep_days = 365
}

resource "google_storage_bucket" "ledger" {
  count = var.identity ? 1 : 0

  project  = var.project_id
  name     = "${var.project_id}-ledger"
  location = var.region

  # Access by IAM alone, and never public, whatever a later rule grants.
  uniform_bucket_level_access = true
  public_access_prevention    = "enforced"

  # Written out: OpenTofu never deletes the ledger's objects to remove the bucket.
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

  # A retention policy deletes nothing itself: Storage deletes each object the day after its
  # retention ends, so that the rule never meets one still under it, and no entry is kept longer
  # than needed.
  lifecycle_rule {
    action {
      type = "Delete"
    }
    condition {
      age = local.ledger_keep_days + 1
    }
  }

  # Soft delete is left at Storage's default (seven days): an object deleted by that rule can still
  # be brought back for a week.
}
