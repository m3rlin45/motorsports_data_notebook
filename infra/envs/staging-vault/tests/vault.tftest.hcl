# Both vault configurations use the same resource definitions and no live cloud credentials.
mock_provider "google" {
  mock_data "google_project" {
    defaults = { number = "123456789012" }
  }
}

variables {
  project_id           = "inferno-racing-staging-vault"
  source_id            = "inferno-racing-staging"
  staging              = true
  notification_channel = "projects/inferno-racing-staging-vault/notificationChannels/12345"
}

run "staging_vault" {
  command = plan

  module {
    source = "../../modules/vault"
  }

  assert {
    condition = (
      google_backup_dr_backup_vault.main.project == var.project_id
      && google_backup_dr_backup_vault.main.location == "asia-northeast2"
      && google_backup_dr_backup_vault.main.backup_minimum_enforced_retention_duration == "1209600s"
      && google_backup_dr_backup_vault.main.effective_time == null
      && google_backup_dr_backup_plan.main.project == var.project_id
      && google_backup_dr_backup_plan.main.location == "asia-northeast1"
      && google_backup_dr_backup_plan.main.backup_plan_id == "inferno-main"
      && google_backup_dr_backup_plan.main.log_retention_days == 7
      && one(one(google_backup_dr_backup_plan.main.backup_rules).standard_schedule).hourly_frequency == 12
    )
    error_message = "Staging proves the same cross-region backup plan without a retention lock."
  }

  assert {
    condition = (
      toset(keys(google_storage_bucket.copies)) == toset(["ledger"])
      && google_storage_bucket.copies["ledger"].project == var.project_id
      && google_storage_bucket.copies["ledger"].name == "inferno-racing-staging-vault-ledger"
      && google_storage_bucket.copies["ledger"].location == "asia-northeast2"
      && google_storage_bucket.copies["ledger"].uniform_bucket_level_access
      && google_storage_bucket.copies["ledger"].public_access_prevention == "enforced"
      && !google_storage_bucket.copies["ledger"].force_destroy
      && !one(google_storage_bucket.copies["ledger"].retention_policy).is_locked
      && tonumber(one(google_storage_bucket.copies["ledger"].retention_policy).retention_period) == 86400
      && one(one(google_storage_bucket.copies["ledger"].lifecycle_rule).condition).age == 43
      && google_storage_bucket_iam_member.signin_creates.bucket == "inferno-racing-staging-vault-ledger"
      && google_storage_bucket_iam_member.signin_creates.role == "roles/storage.objectCreator"
      && google_storage_bucket_iam_member.signin_creates.member == "serviceAccount:signin@inferno-racing-staging.iam.gserviceaccount.com"
    )
    error_message = "Staging uses one unlocked private ledger bucket with one-day retention, 43-day expiry and a create-only staging identity."
  }

  assert {
    condition = (
      toset(keys(google_workflows_workflow.health)) == toset(["vault-health"])
      && google_workflows_workflow.health["vault-health"].project == var.project_id
      && google_workflows_workflow.health["vault-health"].user_env_vars["SOURCE_INSTANCE"] == "projects/inferno-racing-staging/instances/main"
      && keys(google_workflows_workflow.health) == keys(google_cloud_scheduler_job.health)
      && keys(google_workflows_workflow.health) == keys(google_monitoring_alert_policy.health_failed)
      && keys(google_workflows_workflow.health) == keys(google_monitoring_alert_policy.health_stopped)
      && one(google_monitoring_alert_policy.health_failed["vault-health"].notification_channels) == var.notification_channel
      && one(google_monitoring_alert_policy.health_stopped["vault-health"].notification_channels) == var.notification_channel
      && length(google_storage_bucket_iam_member.health_reports) == 0
    )
    error_message = "Staging monitors its own backup with the same independent failure and absence notifications, without rehearsal monitoring."
  }
}

# The environment itself must also plan with its configured channel.
run "environment_with_channel" {
  command = plan
}
