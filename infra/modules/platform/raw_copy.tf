# The originals' copy in the vault (#1121): every recording can be made again from them, and nothing else can.
# Once an hour Google's transfer service makes the vault's bucket hold what the raw bucket holds. A file someone
# deletes stays in the raw bucket for its 14 days, so that is not copied; a purge takes it out, so that is. What is
# taken out of the vault can be brought back there for 14 days, whatever happens in this project.
#
# It runs here and not in the vault, which gives this project's transfer agent one bucket to write to (#443 K7).
locals {
  originals_copied = local.raw_store_enabled && var.originals_copy != ""
}

resource "google_project_service" "transfer" {
  count = local.originals_copied ? 1 : 0

  project            = var.project_id
  service            = "storagetransfer.googleapis.com"
  disable_on_destroy = false
}

data "google_storage_transfer_project_service_account" "agent" {
  count = local.originals_copied ? 1 : 0

  project = var.project_id

  depends_on = [google_project_service.transfer]
}

resource "google_storage_bucket_iam_member" "transfer_reads_raw" {
  for_each = local.originals_copied ? toset(["roles/storage.objectViewer", "roles/storage.legacyBucketReader"]) : toset([])

  bucket = google_storage_bucket.raw[0].name
  role   = each.value
  member = "serviceAccount:${data.google_storage_transfer_project_service_account.agent[0].email}"
}

resource "google_storage_transfer_job" "originals" {
  count = local.originals_copied ? 1 : 0

  project     = var.project_id
  description = "Copy the originals to the vault"

  transfer_spec {
    gcs_data_source {
      bucket_name = google_storage_bucket.raw[0].name
    }
    gcs_data_sink {
      bucket_name = var.originals_copy
    }
    # Unfinished uploads are under incoming/ and are not copied.
    object_conditions {
      include_prefixes = ["t/"]
    }
    transfer_options {
      delete_objects_unique_in_sink = true
    }
  }

  # Half an hour after the job runner, which takes out what was purged.
  schedule {
    schedule_start_date {
      year  = 2026
      month = 1
      day   = 1
    }
    start_time_of_day {
      hours   = 0
      minutes = 37
      seconds = 0
      nanos   = 0
    }
    repeat_interval = "3600s"
  }

  depends_on = [google_storage_bucket_iam_member.transfer_reads_raw]
}

# A run that is refused writes no error to the metric, and a good run counts at least the files it skipped (staging,
# 2026-12-25). So the alert looks for good runs. An empty raw bucket opens it too.
resource "google_monitoring_alert_policy" "originals_not_copied" {
  count = local.originals_copied ? 1 : 0

  project      = var.project_id
  display_name = "The originals are not copied to the vault"
  combiner     = "OR"
  user_labels  = { mails = "owner" }

  conditions {
    display_name = "No good copy for four hours, or a file that could not be copied"

    condition_prometheus_query_language {
      query               = <<-EOT
        sum(increase(storagetransfer_googleapis_com:transferjob_copied_objects_count{monitored_resource="storage_transfer_job",status!="failed"}[4h])) < 1
        or absent_over_time(storagetransfer_googleapis_com:transferjob_copied_objects_count{monitored_resource="storage_transfer_job"}[4h])
        or sum(increase(storagetransfer_googleapis_com:transferjob_copied_objects_count{monitored_resource="storage_transfer_job",status="failed"}[4h])) > 0
      EOT
      duration            = "0s"
      evaluation_interval = "300s"
    }
  }

  alert_strategy {
    notification_prompts = ["OPENED"]
  }

  notification_channels = []

  documentation {
    mime_type = "text/markdown"
    subject   = "${var.environment}: the originals are not copied to the vault"
    content   = <<-EOT
      The hourly copy of the uploaded files to the vault has not worked for four hours. See why:

          gcloud transfer operations list --project=${var.project_id} --limit=5

      If files disappeared from this project, do not wait: the vault keeps what was taken out of it for 14 days. infra/README.md, "The originals in the vault".
    EOT
  }

  lifecycle {
    ignore_changes = [notification_channels]
  }

  depends_on = [google_storage_transfer_job.originals]
}
