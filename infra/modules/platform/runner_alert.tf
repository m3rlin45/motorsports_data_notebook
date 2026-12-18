# The owner hears when the job runner stops (#433, ruling 111): two alerts on the job's finished
# executions, mailed to the owner. Behind production's switch, with the job (jobs.tf).
#
#   "The job runner failed"       an execution of the job failed: one is enough
#   "The job runner has not run"  no execution of the job has finished, either way, for 3.5 hours
#
# The owner's address is in no file, plan or state of this repository, which is public. The owner
# makes the mail's channel once, by hand, with infra/bootstrap/owner_alerts.sh, which asks for the
# address and adds the channel to both policies; OpenTofu declares the policies with no channel and
# ignores their channels from then on, so an apply neither needs the channel nor takes it away. A
# data source that read the channel would put its address in the state, so none is used. The
# script finds the policies, and its own channel, by the label mails=owner.
#
# The metric is Cloud Run's run.googleapis.com/job/completed_execution_count (a count of finished
# executions, by result: "succeeded" or "failed"). A finished execution writes a point of 1 and a
# few minutes of 0s, and nothing is written between executions (as read in staging, 2026-12-17).
#
# One mail an incident: each policy mails when its incident opens and not again while it stays
# open, nor when it closes (notification_prompts). What closes each is said in its documentation,
# which is the mail's text.

locals {
  # The job's finished executions, of either result.
  jobs_finished = var.identity ? join(" AND ", [
    "resource.type = \"cloud_run_job\"",
    "resource.labels.job_name = \"${google_cloud_run_v2_job.jobs[0].name}\"",
    "metric.type = \"run.googleapis.com/job/completed_execution_count\"",
  ]) : ""
}

# Opens at the first failed execution: the sum of failures over the last two hours above 0, at once
# (no retest window). A job failing every hour keeps that sum above 0, so a run of failures is one
# incident. It closes once two hours have passed without a failure: the sum is 0 again, or, the
# series having stopped, the 30 minutes of auto_close have run out after Monitoring's wait of at
# least 15 (evaluationMissingData is not read with a zero retest window). Without auto_close an
# incident left by one failure would stay open for Google's default of seven days, and a second
# failure within them would mail nobody.
resource "google_monitoring_alert_policy" "jobs_failed" {
  count = var.identity ? 1 : 0

  project      = var.project_id
  display_name = "The job runner failed"
  combiner     = "OR"
  user_labels  = { mails = "owner" }

  conditions {
    display_name = "Failed executions of the job runner over the last two hours"

    condition_threshold {
      filter          = "${local.jobs_finished} AND metric.labels.result = \"failed\""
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

  # Set by infra/bootstrap/owner_alerts.sh, never here (above).
  notification_channels = []

  documentation {
    mime_type = "text/markdown"
    subject   = "${var.environment}: the job runner failed"
    content   = <<-EOT
      An execution of the job runner (the Cloud Run job `jobs`, in ${var.project_id}) failed. What it did is in the execution's log, whose address the second command gives:

          gcloud run jobs executions list --job=jobs --region=${var.region} --project=${var.project_id}
          gcloud run jobs executions describe EXECUTION --region=${var.region} --project=${var.project_id}

      A kind of the sweep that fails is logged and the next kinds still run; the next hour runs it again. This alert mails once: it closes two to three hours after the last failure, and a failure after that mails again. infra/README.md, "The job runner".
    EOT
  }

  lifecycle {
    ignore_changes = [notification_channels]
  }

  depends_on = [google_project_service.off_switch_api]
}

# Opens when no execution of the job has finished, succeeded or failed, for three and a half hours:
# the scheduler stopped or paused, or its start refused. The results are summed into
# one series first, or the failed series alone would go absent hours after any failure while the
# job runs well. A failing job keeps finishing, so it mails by the alert above and not by this one.
# The job starts at seven past every hour and a run takes a minute: three and a half hours is
# three starts in a row with nothing finished, and a half hour for the run and the metric's delay.
# A deploy, or a start lost once, misses one hour at most and mails nobody. It closes at the next
# finished execution.
#
# What it cannot see: Monitoring judges absence only on a series that has written a point since
# the policy was made or last changed (an apply that changes it, or the owner's script adding the
# channel). A job that has not finished once since then, one whose every start has been refused
# from the first apply for instance, never opens it; nor does a job that has been deleted, whose
# series Monitoring leaves out. infra/bootstrap/owner_alerts.sh check says when the job last
# finished.
resource "google_monitoring_alert_policy" "jobs_absent" {
  count = var.identity ? 1 : 0

  project      = var.project_id
  display_name = "The job runner has not run"
  combiner     = "OR"
  user_labels  = { mails = "owner" }

  conditions {
    display_name = "No finished execution of the job runner for three and a half hours"

    condition_absent {
      filter   = local.jobs_finished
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

  # Set by infra/bootstrap/owner_alerts.sh, never here (above).
  notification_channels = []

  documentation {
    mime_type = "text/markdown"
    subject   = "${var.environment}: the job runner has not run"
    content   = <<-EOT
      No execution of the job runner (the Cloud Run job `jobs`, in ${var.project_id}) has finished for three and a half hours. Cloud Scheduler's `jobs-hourly` starts it at seven past every hour; see whether it is paused and what its last attempts said, and the job's last executions:

          gcloud scheduler jobs describe jobs-hourly --location=${var.region} --project=${var.project_id}
          gcloud run jobs executions list --job=jobs --region=${var.region} --project=${var.project_id}

      This alert mails once and closes at the next finished execution. infra/README.md, "The job runner".
    EOT
  }

  lifecycle {
    ignore_changes = [notification_channels]
  }

  depends_on = [google_project_service.off_switch_api]
}
