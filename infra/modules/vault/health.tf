# The checks read vault-owned state even after a source project loss. Each
# workflow has its own outcome and absence alerts so one incident cannot mask another.
locals {
  checks = var.enable_monitoring ? merge({
    vault-health = {
      subject  = "database backup"
      workflow = "health.workflow.yaml"
      environment = {
        VAULT           = google_backup_dr_backup_vault.main.id
        SOURCE_INSTANCE = "projects/${local.source_id}/instances/main"
      }
    }
    }, var.staging ? {} : {
    vault-rehearsal = {
      subject  = "restore rehearsal"
      workflow = "rehearsal.workflow.yaml"
      environment = {
        REHEARSAL_BUCKET = google_storage_bucket.copies["rehearsals"].name
      }
    }
  }) : {}
}

resource "google_service_account" "check" {
  for_each = local.checks

  project      = local.project_id
  account_id   = each.key
  display_name = "Read ${each.value.subject} status"

  depends_on = [google_project_service.api]
}

resource "google_project_iam_member" "health" {
  count = var.enable_monitoring ? 1 : 0

  project = local.project_id
  role    = "roles/backupdr.backupvaultViewer"
  member  = "serviceAccount:${google_service_account.check["vault-health"].email}"
}

resource "google_storage_bucket_iam_member" "health_reports" {
  count = var.enable_monitoring && !var.staging ? 1 : 0

  bucket = google_storage_bucket.copies["rehearsals"].name
  role   = "roles/storage.objectViewer"
  member = "serviceAccount:${google_service_account.check["vault-rehearsal"].email}"
}

resource "google_workflows_workflow" "health" {
  for_each = local.checks

  project         = local.project_id
  region          = local.region
  name            = each.key
  service_account = google_service_account.check[each.key].id
  source_contents = file("${path.module}/${each.value.workflow}")

  call_log_level = "LOG_NONE"
  user_env_vars  = each.value.environment

  depends_on = [google_project_service.api, google_project_iam_member.health, google_storage_bucket_iam_member.health_reports]
}

resource "google_service_account" "schedule" {
  count = var.enable_monitoring ? 1 : 0

  project      = local.project_id
  account_id   = "vault-schedule"
  display_name = "Starts recovery status checks"

  depends_on = [google_project_service.api]
}

resource "google_project_iam_member" "schedule" {
  count = var.enable_monitoring ? 1 : 0

  project = local.project_id
  role    = "roles/workflows.invoker"
  member  = "serviceAccount:${google_service_account.schedule[0].email}"
}

resource "google_cloud_scheduler_job" "health" {
  for_each = local.checks

  project   = local.project_id
  region    = local.region
  name      = each.key
  schedule  = "15,45 * * * *"
  time_zone = "UTC"

  http_target {
    http_method = "POST"
    uri         = "https://workflowexecutions.googleapis.com/v1/${google_workflows_workflow.health[each.key].id}/executions"
    body        = base64encode("{}")
    headers     = { "Content-Type" = "application/json" }

    oauth_token {
      service_account_email = google_service_account.schedule[0].email
    }
  }

  depends_on = [google_project_iam_member.schedule]
}

resource "google_monitoring_alert_policy" "health_failed" {
  for_each = local.checks

  project      = local.project_id
  display_name = "Vault ${each.value.subject} check failed"
  combiner     = "OR"
  user_labels  = { mails = "owner" }

  conditions {
    display_name = "A vault ${each.value.subject} check failed or was cancelled"

    condition_threshold {
      filter = join(" AND ", [
        "resource.type = \"workflows.googleapis.com/Workflow\"",
        "resource.labels.workflow_id = \"${each.key}\"",
        "metric.type = \"workflows.googleapis.com/finished_execution_count\"",
        "metric.labels.status != \"SUCCEEDED\"",
      ])
      comparison      = "COMPARISON_GT"
      threshold_value = 0
      duration        = "0s"

      aggregations {
        alignment_period     = "3600s"
        per_series_aligner   = "ALIGN_SUM"
        cross_series_reducer = "REDUCE_SUM"
      }

      trigger {
        count = 1
      }
    }
  }

  alert_strategy {
    auto_close           = "3600s"
    notification_prompts = ["OPENED"]

    notification_channel_strategy {
      notification_channel_names = [var.notification_channel]
      renotify_interval          = "86400s"
    }
  }

  documentation {
    mime_type = "text/markdown"
    content   = "Inspect the ${each.key} workflow's latest failed execution in Osaka and follow infra/envs/vault/README.md."
  }

  enabled               = true
  notification_channels = [var.notification_channel]

  depends_on = [google_workflows_workflow.health]
}

# PromQL also detects a check whose schedule never ran or whose metric series disappeared.
resource "google_monitoring_alert_policy" "health_stopped" {
  for_each = local.checks

  project      = local.project_id
  display_name = "Vault ${each.value.subject} checks have stopped"
  combiner     = "OR"
  user_labels  = { mails = "owner" }

  conditions {
    display_name = "No finished ${each.value.subject} check over 90 minutes"

    condition_prometheus_query_language {
      query               = <<-EOT
        sum(increase(workflows_googleapis_com:finished_execution_count{monitored_resource="workflows.googleapis.com/Workflow",workflow_id="${each.key}"}[90m])) < 1
        or absent_over_time(workflows_googleapis_com:finished_execution_count{monitored_resource="workflows.googleapis.com/Workflow",workflow_id="${each.key}"}[90m])
      EOT
      duration            = "0s"
      evaluation_interval = "300s"
    }
  }

  alert_strategy {
    notification_prompts = ["OPENED"]

    notification_channel_strategy {
      notification_channel_names = [var.notification_channel]
      renotify_interval          = "86400s"
    }
  }

  documentation {
    mime_type = "text/markdown"
    content   = "Inspect the ${each.key} schedule and Workflows in the Osaka vault, then follow infra/envs/vault/README.md."
  }

  enabled               = true
  notification_channels = [var.notification_channel]

  depends_on = [google_workflows_workflow.health]
}

# The managed restore-verification feature is allowlisted and its templates/plans
# are configured using the CLI. Its job logs are still in the independent production vault.
resource "google_monitoring_alert_policy" "restore_failed" {
  count = var.enable_monitoring && !var.staging ? 1 : 0

  project      = local.project_id
  display_name = "Vault automated restore verification failed"
  combiner     = "OR"
  user_labels  = { mails = "owner" }

  conditions {
    display_name = "A managed restore verification failed or was skipped"

    condition_matched_log {
      filter = <<-EOT
        resource.type="backupdr.googleapis.com/BackupDRProject"
        AND log_id("backupdr.googleapis.com/bdr_restore_verification_jobs")
        AND (jsonPayload.jobStatus="FAILED" OR jsonPayload.jobStatus="SKIPPED")
      EOT
    }
  }

  alert_strategy {
    auto_close = "1800s"
    notification_rate_limit {
      period = "300s"
    }
  }

  documentation {
    mime_type = "text/markdown"
    content   = "Inspect Backup and DR restore verification in the vault and verify cleanup of the isolated test target. See infra/envs/vault/README.md."
  }

  enabled               = true
  notification_channels = [var.notification_channel]

  depends_on = [google_project_service.api]
}
