# The vault is planned against stand-ins. CI has no vault credentials or state.
mock_provider "google" {
  mock_data "google_project" {
    defaults = { number = "123456789012" }
  }
  mock_data "google_storage_transfer_project_service_account" {
    defaults = { member = "serviceAccount:transfer@vault.example" }
  }
}

run "initial_vault" {
  command = plan

  assert {
    condition = (
      google_backup_dr_backup_vault.main.project == "inferno-racing-vault"
      && google_backup_dr_backup_vault.main.location == "asia-northeast2"
      && google_backup_dr_backup_vault.main.backup_minimum_enforced_retention_duration == "1209600s"
      && google_backup_dr_backup_plan.main.location == "asia-northeast1"
      && google_backup_dr_backup_plan.main.log_retention_days == 7
      && one(google_backup_dr_backup_plan.main.backup_rules).backup_retention_days == 14
    )
    error_message = "The backup plan must keep fourteen-day database backups in Osaka and retain Tokyo transaction logs."
  }

  assert {
    condition = (
      tonumber(google_storage_bucket.copies["ledger"].retention_policy[0].retention_period) == 365 * 86400
      && tonumber(google_storage_bucket.copies["operator-log"].retention_policy[0].retention_period) == 180 * 86400
      && alltrue([for bucket in google_storage_bucket.copies : (
        bucket.location == "asia-northeast2"
        && bucket.uniform_bucket_level_access
        && bucket.public_access_prevention == "enforced"
        && !bucket.force_destroy
        && !bucket.retention_policy[0].is_locked
      )])
    )
    error_message = "Vault buckets must retain the ledger and operator history in Osaka, privately, without force destruction or premature locking."
  }

  assert {
    condition = (
      length(google_storage_bucket_iam_member.signin_creates) == 2
      && alltrue([for binding in google_storage_bucket_iam_member.signin_creates : (
        binding.role == "roles/storage.objectCreator"
        && binding.member == "serviceAccount:signin@inferno-racing-prod.iam.gserviceaccount.com"
      )])
      && alltrue([for binding in google_storage_bucket_iam_member.transfer_destination : contains(["roles/storage.objectCreator", "roles/storage.objectViewer", "roles/storage.legacyBucketReader"], binding.role)])
    )
    error_message = "Only production sign-in can append directly and the copy agent cannot overwrite or delete destination objects."
  }

  assert {
    condition     = length(google_storage_transfer_job.pull) == 0 && length(google_workflows_workflow.health) == 0
    error_message = "Creating the vault must precede attaching production and enabling the pulls."
  }
}

run "enabled_transfers" {
  command = plan

  variables {
    enable_transfers     = true
    notification_channel = "projects/inferno-racing-vault/notificationChannels/123"
  }

  assert {
    condition = (
      length(google_storage_transfer_job.pull) == 2
      && alltrue([for name, transfer in google_storage_transfer_job.pull : (
        transfer.project == "inferno-racing-vault"
        && transfer.transfer_spec[0].gcs_data_source[0].bucket_name == "inferno-racing-prod-${name}"
        && transfer.transfer_spec[0].gcs_data_sink[0].bucket_name == "inferno-racing-vault-${name}"
        && transfer.transfer_spec[0].gcs_data_sink[0].path == (name == "ledger" ? "archive/" : "")
        && transfer.schedule[0].repeat_interval == "3600s"
        && transfer.transfer_spec[0].transfer_options[0].overwrite_when == "NEVER"
        && !transfer.transfer_spec[0].transfer_options[0].delete_objects_unique_in_sink
        && !transfer.transfer_spec[0].transfer_options[0].delete_objects_from_source_after_transfer
      )])
    )
    error_message = "The vault must pull from production alone each hour, keeping ledger mirrors in archive/ and preventing overwrites or deletion."
  }

  assert {
    condition = (
      google_cloud_scheduler_job.health[0].region == "asia-northeast2"
      && google_workflows_workflow.health[0].project == "inferno-racing-vault"
      && google_monitoring_alert_policy.health_failed[0].project == "inferno-racing-vault"
      && google_monitoring_alert_policy.health_stopped[0].project == "inferno-racing-vault"
      && google_monitoring_alert_policy.restore_failed[0].project == "inferno-racing-vault"
      && one(google_monitoring_alert_policy.health_failed[0].notification_channels) == var.notification_channel
      && one(google_monitoring_alert_policy.health_stopped[0].notification_channels) == var.notification_channel
      && one(google_monitoring_alert_policy.restore_failed[0].notification_channels) == var.notification_channel
      && can(yamldecode(google_workflows_workflow.health[0].source_contents))
      && google_workflows_workflow.health[0].user_env_vars.SOURCE_PROJECT == "inferno-racing-prod"
    )
    error_message = "The schedule, check and alerts all belong to the independent vault."
  }
}

run "requires_alert_channel" {
  command = plan

  variables {
    enable_transfers = true
  }

  expect_failures = [var.notification_channel]
}
