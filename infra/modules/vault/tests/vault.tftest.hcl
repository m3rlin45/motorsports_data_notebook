# Both vault configurations use the same resource definitions and no live cloud credentials.
mock_provider "google" {
  mock_data "google_project" {
    defaults = { number = "123456789012" }
  }
}

variables {
  project_id           = "inferno-racing-vault"
  source_id            = "inferno-racing-prod"
  staging              = false
  notification_channel = "projects/inferno-racing-vault/notificationChannels/12345"
}

run "production_vault" {
  command = plan

  assert {
    condition = (
      google_backup_dr_backup_vault.main.project == var.project_id
      && google_backup_dr_backup_vault.main.location == "asia-northeast2"
      && google_backup_dr_backup_vault.main.backup_minimum_enforced_retention_duration == "1209600s"
      && google_backup_dr_backup_vault.main.deletion_policy == "PREVENT"
      && google_backup_dr_backup_vault.main.effective_time == null
      && google_backup_dr_backup_plan.main.project == var.project_id
      && google_backup_dr_backup_plan.main.location == "asia-northeast1"
      && google_backup_dr_backup_plan.main.backup_plan_id == "production-main"
      && google_backup_dr_backup_plan.main.log_retention_days == 7
      && google_backup_dr_backup_plan.main.deletion_policy == "PREVENT"
      && one(google_backup_dr_backup_plan.main.backup_rules).backup_retention_days == 14
      && one(one(google_backup_dr_backup_plan.main.backup_rules).standard_schedule).hourly_frequency == 12
      && google_resource_manager_lien.vault.deletion_policy == "PREVENT"
      && contains(google_resource_manager_lien.vault.restrictions, "resourcemanager.projects.delete")
    )
    error_message = "The production vault keeps fourteen-day database backups in Osaka without a premature retention lock. Its plan runs twice daily, retaining Tokyo transaction logs."
  }

  assert {
    condition = (
      toset(keys(google_storage_bucket.copies)) == toset(["ledger", "rehearsals"])
      && tonumber(one(google_storage_bucket.copies["ledger"].retention_policy).retention_period) == 42 * 86400
      && tonumber(one(google_storage_bucket.copies["rehearsals"].retention_policy).retention_period) == 365 * 86400
      && one(one(google_storage_bucket.copies["ledger"].lifecycle_rule).condition).age == 43
      && one(one(google_storage_bucket.copies["rehearsals"].lifecycle_rule).condition).age == 366
      && alltrue([for bucket in google_storage_bucket.copies : (
        bucket.project == var.project_id
        && bucket.location == "asia-northeast2"
        && bucket.uniform_bucket_level_access
        && bucket.public_access_prevention == "enforced"
        && !bucket.force_destroy
        && !one(bucket.retention_policy).is_locked
        && one(one(bucket.lifecycle_rule).action).type == "Delete"
      )])
    )
    error_message = "Osaka keeps private ledger and rehearsal buckets for their approved retention windows."
  }

  assert {
    condition = (
      google_storage_bucket_iam_member.signin_creates.bucket == "inferno-racing-vault-ledger"
      && google_storage_bucket_iam_member.signin_creates.role == "roles/storage.objectCreator"
      && google_storage_bucket_iam_member.signin_creates.member == "serviceAccount:signin@inferno-racing-prod.iam.gserviceaccount.com"
      && !contains(keys(google_project_service.api), "storagetransfer.googleapis.com")
    )
    error_message = "Sign-in can create ledger objects directly and the vault has no transfer service."
  }
}

run "staging_vault" {
  command = plan
  variables {
    project_id           = "inferno-racing-staging-vault"
    source_id            = "inferno-racing-staging"
    staging              = true
    notification_channel = "projects/inferno-racing-staging-vault/notificationChannels/12345"
  }

  assert {
    condition = (
      google_backup_dr_backup_vault.main.project == var.project_id
      && google_backup_dr_backup_vault.main.location == "asia-northeast2"
      && google_backup_dr_backup_vault.main.backup_minimum_enforced_retention_duration == "1209600s"
      && google_backup_dr_backup_vault.main.effective_time == null
      && google_backup_dr_backup_plan.main.project == var.project_id
      && google_backup_dr_backup_plan.main.location == "asia-northeast1"
      && google_backup_dr_backup_plan.main.backup_plan_id == "staging-main"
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
}

run "staging_refuses_locks" {
  command = plan

  variables {
    project_id            = "inferno-racing-staging-vault"
    source_id             = "inferno-racing-staging"
    staging               = true
    notification_channel  = "projects/inferno-racing-staging-vault/notificationChannels/12345"
    lock_object_retention = true
    backup_lock_time      = "2027-01-01T00:00:00Z"
  }
  expect_failures = [var.lock_object_retention, var.backup_lock_time]
}

run "missing_channel_refuses_plan" {
  command = plan
  variables {
    notification_channel = ""
  }

  expect_failures = [var.notification_channel]
}

run "foreign_channel_refuses_plan" {
  command = plan
  variables {
    notification_channel = "projects/inferno-racing-staging-vault/notificationChannels/12345"
  }

  expect_failures = [var.notification_channel]
}
