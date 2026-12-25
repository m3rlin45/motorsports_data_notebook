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

  module {
    source = "../../modules/vault"
  }

  assert {
    condition = (
      google_backup_dr_backup_vault.main.project == var.project_id
      && google_backup_dr_backup_vault.main.location == "asia-northeast2"
      && google_backup_dr_backup_vault.main.backup_minimum_enforced_retention_duration == "1209600s"
      && google_backup_dr_backup_vault.main.deletion_policy == "PREVENT"
      && google_backup_dr_backup_vault.main.effective_time == null
      && google_backup_dr_backup_plan.main.project == var.project_id
      && google_backup_dr_backup_plan.main.location == "asia-northeast1"
      && google_backup_dr_backup_plan.main.backup_plan_id == "inferno-main"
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

  assert {
    condition = (
      toset(keys(google_workflows_workflow.health)) == toset(["vault-health", "vault-rehearsal"])
      && keys(google_service_account.check) == keys(google_workflows_workflow.health)
      && alltrue([for name, workflow in google_workflows_workflow.health : (
        workflow.name == name && workflow.project == var.project_id
        && workflow.region == "asia-northeast2"
        && workflow.call_log_level == "LOG_NONE"
        && can(yamldecode(workflow.source_contents))
      )])
      && google_workflows_workflow.health["vault-health"].user_env_vars["SOURCE_INSTANCE"] == "projects/inferno-racing-prod/instances/main"
      && google_workflows_workflow.health["vault-rehearsal"].user_env_vars["REHEARSAL_BUCKET"] == "inferno-racing-vault-rehearsals"
      && google_project_iam_member.health[0].project == var.project_id
      && google_project_iam_member.health[0].role == "roles/backupdr.backupvaultViewer"
      && google_storage_bucket_iam_member.health_reports[0].bucket == "inferno-racing-vault-rehearsals"
      && google_storage_bucket_iam_member.health_reports[0].role == "roles/storage.objectViewer"
      && google_project_iam_member.schedule[0].role == "roles/workflows.invoker"
      && google_project_iam_member.schedule[0].project == var.project_id
    )
    error_message = "The production workflows must be independent, use vault-owned data and need only read and execution access in the vault project."
  }

  assert {
    condition = (
      keys(google_cloud_scheduler_job.health) == keys(google_workflows_workflow.health)
      && alltrue([for name, job in google_cloud_scheduler_job.health : (
        job.name == name && job.project == var.project_id
        && job.region == "asia-northeast2"
        && job.schedule == "15,45 * * * *" && job.time_zone == "UTC"
        && one(job.http_target).http_method == "POST"
      )])
      && keys(google_monitoring_alert_policy.health_failed) == keys(google_workflows_workflow.health)
      && keys(google_monitoring_alert_policy.health_stopped) == keys(google_workflows_workflow.health)
      && alltrue([for name, policy in google_monitoring_alert_policy.health_failed : (
        policy.project == var.project_id && policy.enabled
        && one(policy.notification_channels) == var.notification_channel
        && strcontains(one(one(policy.conditions).condition_threshold).filter, "resource.labels.workflow_id = \"${name}\"")
        && strcontains(one(one(policy.conditions).condition_threshold).filter, "metric.labels.status != \"SUCCEEDED\"")
        && one(one(policy.alert_strategy).notification_channel_strategy).renotify_interval == "86400s"
        && one(one(one(policy.alert_strategy).notification_channel_strategy).notification_channel_names) == var.notification_channel
      )])
      && alltrue([for name, policy in google_monitoring_alert_policy.health_stopped : (
        policy.project == var.project_id && policy.enabled
        && one(policy.notification_channels) == var.notification_channel
        && strcontains(one(one(policy.conditions).condition_prometheus_query_language).query, "workflow_id=\"${name}\"")
        && strcontains(one(one(policy.conditions).condition_prometheus_query_language).query, "absent_over_time")
        && strcontains(one(one(policy.conditions).condition_prometheus_query_language).query, "[90m]")
      )])
    )
    error_message = "Each check must run every half hour and have its own failure and stopped-execution policy. Failure notifications repeat daily."
  }
}

run "the_originals_wait_for_a_transfer_agent" {
  command = plan

  module {
    source = "../../modules/vault"
  }

  assert {
    condition     = length(google_storage_bucket.originals) == 0 && length(google_storage_bucket_iam_member.transfer_writes_originals) == 0
    error_message = "Without an agent the vault has no bucket for the uploaded files."
  }
}

run "the_originals_can_be_brought_back_for_fourteen_days" {
  command = plan

  module {
    source = "../../modules/vault"
  }

  variables {
    transfer_agent = "project-123456789012@storage-transfer-service.iam.gserviceaccount.com"
  }

  assert {
    condition = (
      google_storage_bucket.originals[0].project == var.project_id
      && google_storage_bucket.originals[0].name == "inferno-racing-vault-originals"
      && google_storage_bucket.originals[0].location == "asia-northeast2"
      && google_storage_bucket.originals[0].uniform_bucket_level_access
      && google_storage_bucket.originals[0].public_access_prevention == "enforced"
      && !google_storage_bucket.originals[0].force_destroy
      && tonumber(one(google_storage_bucket.originals[0].soft_delete_policy).retention_duration_seconds) == 14 * 86400
      && length(google_storage_bucket.originals[0].retention_policy) == 0
      && toset(keys(google_storage_bucket_iam_member.transfer_writes_originals)) == toset(["roles/storage.legacyBucketWriter", "roles/storage.objectViewer"])
      && alltrue([for grant in google_storage_bucket_iam_member.transfer_writes_originals : (
        grant.bucket == "inferno-racing-vault-originals" && grant.member == "serviceAccount:${var.transfer_agent}"
      )])
    )
    error_message = "The source's transfer agent alone writes to a private bucket in Osaka, and what it deletes stays for 14 days."
  }
}

run "another_account_as_transfer_agent_refuses_plan" {
  command = plan

  module {
    source = "../../modules/vault"
  }

  variables {
    transfer_agent = "pipeline@inferno-racing-prod.iam.gserviceaccount.com"
  }

  expect_failures = [var.transfer_agent]
}

run "missing_channel_refuses_plan" {
  command = plan

  module {
    source = "../../modules/vault"
  }

  variables {
    notification_channel = ""
  }

  expect_failures = [var.notification_channel]
}

run "foreign_channel_refuses_plan" {
  command = plan

  module {
    source = "../../modules/vault"
  }

  variables {
    notification_channel = "projects/inferno-racing-staging-vault/notificationChannels/12345"
  }

  expect_failures = [var.notification_channel]
}

run "only_explicit_disable_removes_monitoring" {
  command = plan

  module {
    source = "../../modules/vault"
  }

  variables {
    enable_monitoring    = false
    notification_channel = ""
  }

  assert {
    condition = (
      length(google_workflows_workflow.health) == 0
      && length(google_cloud_scheduler_job.health) == 0
      && length(google_monitoring_alert_policy.health_failed) == 0
      && length(google_monitoring_alert_policy.health_stopped) == 0
      && length(google_service_account.check) == 0
      && length(google_service_account.schedule) == 0
    )
    error_message = "Disabling monitoring explicitly removes the check resources."
  }
}

# The environment itself must also plan with its configured channel.
run "environment_with_channel" {
  command = plan
}
