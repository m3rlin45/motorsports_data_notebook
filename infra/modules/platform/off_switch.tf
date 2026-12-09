# The Hosting off switch (#449 A5; #435 C5; #442).
#
# Transfer through Hosting is billed by the byte and cannot be spend-capped. An alert on the bytes
# Hosting has sent starts a workflow that disables the sites, so that a flood on a page is an
# outage and not a bill. They stay off until the operator turns them back on.
#
# One switch for the project (#434 B10): the alert sums every site's bytes and names none, so the
# workflow disables every site there is, whichever one was flooded.
#
#   alert  ->  notification channel  ->  topic  ->  Eventarc trigger  ->  workflow  ->  Hosting

locals {
  off_switch_apis = [
    "eventarc.googleapis.com",
    "monitoring.googleapis.com",
    "workflowexecutions.googleapis.com",
    "workflows.googleapis.com",
  ]
}

data "google_project" "this" {
  project_id = var.project_id
}

resource "google_project_service" "off_switch_api" {
  for_each = toset(local.off_switch_apis)

  project            = var.project_id
  service            = each.value
  disable_on_destroy = false
}

# Workflows' and Eventarc's own identities in the project. Turning an API on does not make its
# identity at once, and a workflow cannot be made before Workflows' own exists ("service agent
# does not exist", staging's first apply), so each is asked for by name.
resource "google_project_service_identity" "off_switch" {
  provider = google-beta
  for_each = toset(["eventarc.googleapis.com", "workflows.googleapis.com"])

  project = var.project_id
  service = each.value

  depends_on = [google_project_service.off_switch_api]
}

# A new identity's role takes some minutes to be honoured: staging's first apply was refused at
# the trigger ("caller does not have required permission to use project") right after the
# identities were made, and passed when run again. The wait happens once, when they are made, and
# it is not always enough: production's first apply waited it out and was refused all the same,
# and passed when its run was started again five minutes later (infra/README.md, step 2a).
resource "time_sleep" "off_switch_identities_settle" {
  create_duration = "120s"

  depends_on = [google_project_service_identity.off_switch]
}

# --- The workflow and its identity ---------------------------------------------------------------

# The switch's identity can change this project's Hosting sites and do nothing else: releasing
# "disabled" is a change to a site, and Hosting has no narrower permission.
resource "google_service_account" "hosting_off" {
  project      = var.project_id
  account_id   = "hosting-off-switch"
  display_name = "The Hosting off switch (can disable the sites)"
}

resource "google_project_iam_custom_role" "hosting_off" {
  project     = var.project_id
  role_id     = "hostingOffSwitch"
  title       = "Hosting off switch"
  description = "Release a Hosting site as disabled (#449 A5)."
  permissions = ["firebasehosting.sites.update"]
}

resource "google_project_iam_member" "hosting_off" {
  project = var.project_id
  role    = google_project_iam_custom_role.hosting_off.id
  member  = google_service_account.hosting_off.member
}

resource "google_workflows_workflow" "hosting_off" {
  project         = var.project_id
  region          = var.region
  name            = "hosting-off-switch"
  description     = "Disables every Hosting site when the traffic alert fires (#449 A5)."
  service_account = google_service_account.hosting_off.id
  source_contents = replace(
    file("${path.module}/hosting_off.workflow.yaml"),
    "SITE_IDS",
    jsonencode(values(local.sites)),
  )

  deletion_protection = false

  depends_on = [time_sleep.off_switch_identities_settle]
}

# --- From the alert to the workflow --------------------------------------------------------------

resource "google_pubsub_topic" "hosting_off" {
  project = var.project_id
  name    = "hosting-off-switch"
}

resource "google_monitoring_notification_channel" "hosting_off" {
  project      = var.project_id
  display_name = "The Hosting off switch"
  type         = "pubsub"
  labels = {
    topic = google_pubsub_topic.hosting_off.id
  }

  depends_on = [google_project_service.off_switch_api]
}

# Cloud Monitoring publishes as its own service agent, which exists once the project has a
# Pub/Sub notification channel.
resource "google_pubsub_topic_iam_member" "monitoring_publishes" {
  project = var.project_id
  topic   = google_pubsub_topic.hosting_off.name
  role    = "roles/pubsub.publisher"
  member  = "serviceAccount:service-${data.google_project.this.number}@gcp-sa-monitoring-notification.iam.gserviceaccount.com"

  depends_on = [google_monitoring_notification_channel.hosting_off]
}

# The trigger's identity can start a workflow and do nothing else.
resource "google_service_account" "hosting_off_trigger" {
  project      = var.project_id
  account_id   = "hosting-off-trigger"
  display_name = "Starts the Hosting off switch (can start a workflow)"
}

resource "google_project_iam_member" "hosting_off_trigger" {
  project = var.project_id
  role    = "roles/workflows.invoker"
  member  = google_service_account.hosting_off_trigger.member
}

resource "google_eventarc_trigger" "hosting_off" {
  project         = var.project_id
  location        = var.region
  name            = "hosting-off-switch"
  service_account = google_service_account.hosting_off_trigger.email

  matching_criteria {
    attribute = "type"
    value     = "google.cloud.pubsub.topic.v1.messagePublished"
  }

  transport {
    pubsub {
      topic = google_pubsub_topic.hosting_off.id
    }
  }

  destination {
    workflow = google_workflows_workflow.hosting_off.id
  }

  depends_on = [
    google_project_iam_member.hosting_off_trigger,
    time_sleep.off_switch_identities_settle,
  ]
}

# --- The alert -----------------------------------------------------------------------------------

resource "google_monitoring_alert_policy" "hosting_bytes" {
  project      = var.project_id
  display_name = "Hosting sent too much in a day (starts the off switch)"
  combiner     = "OR"

  conditions {
    display_name = "Bytes sent by Hosting over the last day, every name of every site together"

    condition_threshold {
      filter          = "resource.type = \"firebase_domain\" AND metric.type = \"firebasehosting.googleapis.com/network/sent_bytes_count\""
      comparison      = "COMPARISON_GT"
      threshold_value = var.hosting_off_switch_bytes_per_day
      duration        = "0s"

      aggregations {
        alignment_period     = "86400s"
        per_series_aligner   = "ALIGN_SUM"
        cross_series_reducer = "REDUCE_SUM"
      }

      trigger {
        count = 1
      }
    }
  }

  notification_channels = [google_monitoring_notification_channel.hosting_off.name]

  documentation {
    mime_type = "text/markdown"
    content   = "Firebase Hosting sent more than the day's limit. The off switch has disabled every site of the project. Turn them back on with `infra/bootstrap/hosting_on.sh` once the cause is known (infra/README.md)."
  }

  depends_on = [google_project_service.off_switch_api]
}
