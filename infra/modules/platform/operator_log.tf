# The operator's log (#434 B9; #443 K2), behind production's switch like the rest of what #434
# adds (var.identity): a bucket that keeps what the operator did to a team by command, one entry
# per act, each written once and never replaced. The break-glass writes one when it opens and one
# when it ends (cloud/SignIn/BreakGlassCommand.cs), and delete-team one when it marks a team with
# no owner and one when it restores it (cloud/SignIn/DeleteTeamCommand.cs), each before its
# transaction commits; the job operator-action one of each action of the master tool's it takes,
# before the action's step (cloud/SignIn/OperatorActionCommand.cs). An entry holds
# ids and times, never a reason, a name or an address: the reason is in the team's audit row and in
# the mail to its owner and admins.
#
# The sign-in service's account may create objects here and nothing more: it neither reads,
# replaces nor deletes an entry, and an upload names ifGenerationMatch=0, so a name taken is
# refused rather than written over (cloud/SignIn/OperatorLog.cs). The job runner's account may do
# the same (jobs.tf): its purge writes the ending of a break-glass still live in a team it purges,
# in the same form (cloud/Data/Ledger.cs).
#
# Storage's API is on in every project: the bootstrap turns it on, for the state bucket.

locals {
  # How long each entry is kept, in days: the retention policy and the lifecycle rule below both
  # come from it. 180 days, as the team's audit log keeps its rows (#433, ruling 39), which is
  # where the same break-glass is seen with its reason.
  operator_log_keep_days = 180
}

resource "google_storage_bucket" "operator_log" {
  count = var.identity ? 1 : 0

  project  = var.project_id
  name     = "${var.project_id}-operator-log"
  location = var.region

  # Access by IAM alone, and never public, whatever a later rule grants.
  uniform_bucket_level_access = true
  public_access_prevention    = "enforced"

  # Written out: OpenTofu never deletes the log's entries to remove the bucket.
  force_destroy = false

  # Every entry is kept local.operator_log_keep_days from when it was written: until then Storage
  # refuses to delete or replace it, and the bucket cannot be deleted while it holds one.
  #
  # Left unlocked: while it is, the pipeline and the owner's login can take the policy away and
  # delete entries, so the log is evidence only against everyone else until it is locked. Locking
  # cannot be undone, so the owner is asked at production's switch (infra/README.md, "The
  # break-glass"), as for the ledger.
  retention_policy {
    retention_period = local.operator_log_keep_days * 24 * 60 * 60 # in seconds
    is_locked        = false
  }

  # A retention policy deletes nothing itself: Storage deletes each entry the day after its
  # retention ends, so that the rule never meets one still under it.
  lifecycle_rule {
    action {
      type = "Delete"
    }
    condition {
      age = local.operator_log_keep_days + 1
    }
  }

  # Soft delete is left at Storage's default (seven days).
}

# The sign-in service's account adds entries, by its commands, and does nothing else in the bucket.
resource "google_storage_bucket_iam_member" "sign_in_writes_operator_log" {
  count = var.identity ? 1 : 0

  bucket = google_storage_bucket.operator_log[0].name
  role   = "roles/storage.objectCreator"
  member = "serviceAccount:${google_service_account.sign_in[0].email}"
}
