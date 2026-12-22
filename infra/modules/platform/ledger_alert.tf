# The production security ledger drain must run and confirm its durable copies. Bind the
# owner's notification channel with owner_alerts.sh, as for the existing sweep alerts.
locals {
  ledger_finished = var.identity && var.environment == "production" ? join(" AND ", [
    "resource.type = \"cloud_run_job\"",
    "resource.labels.job_name = \"${google_cloud_run_v2_job.command["security-ledger"].name}\"",
    "metric.type = \"run.googleapis.com/job/completed_execution_count\"",
  ]) : ""
}

resource "google_monitoring_alert_policy" "ledger_failed" {
  count = var.identity && var.environment == "production" ? 1 : 0

  project      = var.project_id
  display_name = "The security ledger drain failed"
  combiner     = "OR"
  user_labels  = { mails = "owner" }

  conditions {
    display_name = "Failed security ledger drains over the last two hours"

    condition_threshold {
      filter          = "${local.ledger_finished} AND metric.labels.result = \"failed\""
      comparison      = "COMPARISON_GT"
      threshold_value = 0
      duration        = "0s"

      aggregations {
        alignment_period     = "7200s"
        per_series_aligner   = "ALIGN_SUM"
        cross_series_reducer = "REDUCE_SUM"
      }

      trigger {
        count = 1
      }
    }
  }

  alert_strategy {
    auto_close           = "1800s"
    notification_prompts = ["OPENED"]
  }

  notification_channels = []

  documentation {
    mime_type = "text/markdown"
    subject   = "${var.environment}: security ledger protection may be incomplete"
    content   = "A security ledger drain failed. Inspect the security-ledger Cloud Run job's completed executions in ${var.project_id}. Committed events remain pending until both required copies are confirmed. Keep uncertain access closed during recovery."
  }

  lifecycle {
    ignore_changes = [notification_channels]
  }

  depends_on = [google_project_service.off_switch_api]
}

resource "google_monitoring_alert_policy" "ledger_absent" {
  count = var.identity && var.environment == "production" ? 1 : 0

  project      = var.project_id
  display_name = "The security ledger drain has not run"
  combiner     = "OR"
  user_labels  = { mails = "owner" }

  conditions {
    display_name = "No finished security ledger drain for three and a half hours"

    condition_absent {
      filter   = local.ledger_finished
      duration = "12600s"

      aggregations {
        alignment_period     = "300s"
        per_series_aligner   = "ALIGN_SUM"
        cross_series_reducer = "REDUCE_SUM"
      }

      trigger {
        count = 1
      }
    }
  }

  alert_strategy {
    notification_prompts = ["OPENED"]
  }

  notification_channels = []

  documentation {
    mime_type = "text/markdown"
    subject   = "${var.environment}: security ledger drain stopped"
    content   = "No security ledger drain has finished for three and a half hours. Inspect the security-ledger-hourly schedule and security-ledger Cloud Run job in ${var.project_id}. Coverage may be incomplete even if independent Storage replication is healthy."
  }

  lifecycle {
    ignore_changes = [notification_channels]
  }

  depends_on = [google_project_service.off_switch_api]
}
