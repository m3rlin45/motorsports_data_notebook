# The health check reads vault-owned state, even if the production project has vanished.
# A failure or a stopped check raises a Monitoring alert in the independent project.
resource "google_service_account" "health" {
  project      = local.project_id
  account_id   = "vault-health"
  display_name = "Read recovery status"

  depends_on = [google_project_service.api]
}

resource "google_project_iam_member" "health" {
  for_each = toset([
    "roles/backupdr.backupvaultViewer",
    "roles/storagetransfer.viewer",
  ])

  project = local.project_id
  role    = each.key
  member  = "serviceAccount:${google_service_account.health.email}"
}

resource "google_storage_bucket_iam_member" "health_reports" {
  bucket = google_storage_bucket.copies["rehearsals"].name
  role   = "roles/storage.objectViewer"
  member = "serviceAccount:${google_service_account.health.email}"
}

resource "google_workflows_workflow" "health" {
  count = var.enable_transfers ? 1 : 0

  project         = local.project_id
  region          = local.region
  name            = "vault-health"
  service_account = google_service_account.health.id
  source_contents = file("${path.module}/health.workflow.yaml")

  # Execution arguments and logs contain no object contents.
  call_log_level = "LOG_NONE"
  user_env_vars = {
    VAULT             = google_backup_dr_backup_vault.main.id
    SOURCE_INSTANCE   = "projects/${local.source_id}/instances/main"
    SOURCE_PROJECT    = local.source_id
    LEDGER_TRANSFER   = google_storage_transfer_job.pull["ledger"].name
    OPERATOR_TRANSFER = google_storage_transfer_job.pull["operator-log"].name
    REHEARSAL_BUCKET  = google_storage_bucket.copies["rehearsals"].name
  }

  depends_on = [google_project_service.api, google_project_iam_member.health]
}

resource "google_service_account" "schedule" {
  project      = local.project_id
  account_id   = "vault-schedule"
  display_name = "Starts recovery status checks"

  depends_on = [google_project_service.api]
}

resource "google_project_iam_member" "schedule" {
  count = var.enable_transfers ? 1 : 0

  project = local.project_id
  role    = "roles/workflows.invoker"
  member  = "serviceAccount:${google_service_account.schedule.email}"
}

resource "google_cloud_scheduler_job" "health" {
  count = var.enable_transfers ? 1 : 0

  project   = local.project_id
  region    = local.region
  name      = "vault-health"
  schedule  = "15,45 * * * *"
  time_zone = "UTC"

  http_target {
    http_method = "POST"
    uri         = "https://workflowexecutions.googleapis.com/v1/${google_workflows_workflow.health[0].id}/executions"
    body        = base64encode("{}")
    headers     = { "Content-Type" = "application/json" }

    oauth_token {
      service_account_email = google_service_account.schedule.email
    }
  }

  depends_on = [google_project_iam_member.schedule]
}

locals {
  health_metric = join(" AND ", [
    "resource.type = \"workflows.googleapis.com/Workflow\"",
    "resource.labels.workflow_id = \"vault-health\"",
    "metric.type = \"workflows.googleapis.com/finished_execution_count\"",
  ])
}

resource "google_monitoring_alert_policy" "health_failed" {
  count = var.enable_transfers ? 1 : 0

  project      = local.project_id
  display_name = "Vault recovery check failed"
  combiner     = "OR"
  user_labels  = { mails = "owner" }

  conditions {
    display_name = "A vault check failed or was cancelled"

    condition_threshold {
      filter          = "${local.health_metric} AND metric.labels.status != \"SUCCEEDED\""
      comparison      = "COMPARISON_GT"
      threshold_value = 0
      duration        = "0s"

      aggregations {
        alignment_period     = "3600s"
        per_series_aligner   = "ALIGN_SUM"
        cross_series_reducer = "REDUCE_SUM"
      }
    }
  }

  alert_strategy {
    auto_close           = "1800s"
    notification_prompts = ["OPENED"]
  }

  documentation {
    mime_type = "text/markdown"
    content   = "Inspect the vault-health workflow's latest failed execution in Osaka. It checks backup age and status, transfer configuration and results, and the rehearsal record. See infra/envs/vault/README.md."
  }

  enabled               = true
  notification_channels = [var.notification_channel]

  depends_on = [google_workflows_workflow.health]
}

# PromQL also catches a schedule with no previous execution (including after deletion).
# Check for actual completed executions as well as missing metric series.
resource "google_monitoring_alert_policy" "health_stopped" {
  count = var.enable_transfers ? 1 : 0

  project      = local.project_id
  display_name = "Vault recovery checks have stopped"
  combiner     = "OR"
  user_labels  = { mails = "owner" }

  conditions {
    display_name = "No finished check over 90 minutes"

    condition_prometheus_query_language {
      query               = <<-EOT
        sum(increase(workflows_googleapis_com:finished_execution_count{monitored_resource="workflows.googleapis.com/Workflow",workflow_id="vault-health"}[90m])) < 1
        or absent_over_time(workflows_googleapis_com:finished_execution_count{monitored_resource="workflows.googleapis.com/Workflow",workflow_id="vault-health"}[90m])
      EOT
      duration            = "0s"
      evaluation_interval = "300s"
    }
  }

  alert_strategy {
    notification_prompts = ["OPENED"]
  }

  documentation {
    mime_type = "text/markdown"
    content   = "The independent status schedule has stopped. Inspect Cloud Scheduler and Workflows in the Osaka vault. See infra/envs/vault/README.md."
  }

  enabled               = true
  notification_channels = [var.notification_channel]

  depends_on = [google_workflows_workflow.health]
}

# The managed restore-verification feature is allowlisted and its templates/plans
# are configured using the CLI. Its job logs are still in our independent project.
resource "google_monitoring_alert_policy" "restore_failed" {
  count = var.enable_transfers ? 1 : 0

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
