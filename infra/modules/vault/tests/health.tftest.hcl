# Mock provider plans exercise monitoring without cloud credentials.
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

run "independent_production_checks" {
  command = plan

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
      && length(google_monitoring_alert_policy.restore_failed) == 1
    )
    error_message = "Each check must run every half hour and have its own failure and stopped-execution policy. Failure notifications repeat daily."
  }
}

run "staging_checks" {
  command = plan

  variables {
    project_id           = "inferno-racing-staging-vault"
    source_id            = "inferno-racing-staging"
    staging              = true
    notification_channel = "projects/inferno-racing-staging-vault/notificationChannels/12345"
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
      && length(google_monitoring_alert_policy.restore_failed) == 0
    )
    error_message = "Staging monitors its own backup with the same independent failure and absence notifications, without rehearsal monitoring."
  }
}

run "only_explicit_disable_removes_monitoring" {
  command = plan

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
      && length(google_monitoring_alert_policy.restore_failed) == 0
      && length(google_service_account.check) == 0
      && length(google_service_account.schedule) == 0
    )
    error_message = "Disabling monitoring explicitly removes the check resources."
  }
}
