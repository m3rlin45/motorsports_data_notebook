# The master tool (#434 B9; slice 8): the operator's service, behind production's switch like the
# rest of what #434 adds (var.identity; sign_in.tf). With the switch off none of it is in the plan.
#
#   the operator's browser --Google sign-in--> Identity-Aware Proxy --as IAP's agent--> Cloud Run "master"
#
# IAP is on the service itself, with no load balancer, at no charge (generally available since
# 2026-03-13). It holds every address of the service: the operator reaches it at its own run.app
# address, which is also the relying-party ID their security keys are enrolled under (infra/README.md,
# "The master tool"). Only a Google identity granted access gets a byte through. The owner's grant
# is made by hand (infra/bootstrap/master_access.sh), so that no person's address is in the
# repository or in this state; the one grant declared here is the pipeline's own, for its check.
#
# Today the service is its shell: the pipeline's two routes and its page (cloud/Master). It has no
# database and no command yet.

# IAP's API, switched on with the service, and IAP's own identity, which reaches the service on the
# operator's behalf and is asked for by name: turning an API on does not make it at once.
resource "google_project_service" "iap" {
  count = var.identity ? 1 : 0

  project = var.project_id
  service = "iap.googleapis.com"

  # An API is never switched off by removing it from here: that is done by hand, knowingly.
  disable_on_destroy = false
}

resource "google_project_service_identity" "iap" {
  provider = google-beta
  count    = var.identity ? 1 : 0

  project = var.project_id
  service = "iap.googleapis.com"

  depends_on = [google_project_service.iap]
}

# A new identity is not at once one IAM knows (jobs.tf, the scheduler's): IAP's agent is granted the
# invoker's role once it is. The wait happens once, when the identity is made.
resource "time_sleep" "iap_identity_settles" {
  count = var.identity ? 1 : 0

  create_duration = "60s"

  depends_on = [google_project_service_identity.iap]
}

# The project's number: IAP's access rules on a Cloud Run service are made under it, not under the
# project's id (hashicorp/terraform-provider-google#23092).
data "google_project" "master" {
  count = var.identity ? 1 : 0

  project_id = var.project_id
}

# The service runs as an account of its own, with no role at all: it reaches nothing yet.
resource "google_service_account" "master" {
  count = var.identity ? 1 : 0

  project      = var.project_id
  account_id   = "master"
  display_name = "The master tool (no roles)"
}

resource "google_cloud_run_v2_service" "master" {
  count = var.identity ? 1 : 0

  project  = var.project_id
  location = var.region
  name     = "master"

  # Reached from anywhere, through IAP alone: IAP is on, and the invoker check stays on, so that a
  # request that does not come through IAP's agent is refused by Cloud Run as well. The run.app
  # address is the tool's only one (no Hosting site, no load balancer).
  ingress              = "INGRESS_TRAFFIC_ALL"
  iap_enabled          = true
  invoker_iam_disabled = false

  # The service holds nothing; the pipeline's identity may replace it. Its name is not to change
  # once a key is enrolled: the relying-party ID is its address.
  deletion_protection = false

  template {
    service_account = google_service_account.master[0].email

    # Scales to zero, one instance at most: one operator.
    scaling {
      min_instance_count = 0
      max_instance_count = 1
    }

    containers {
      # Google's sample container, until the first run of the pipeline deploys the image and the
      # command that makes it the master tool (see ignore_changes).
      image = "us-docker.pkg.dev/cloudrun/container/hello"

      resources {
        limits = {
          cpu    = "1"
          memory = "512Mi"
        }
        cpu_idle          = true
        startup_cpu_boost = true
      }
    }
  }

  lifecycle {
    # As the other services (main.tf): the deploy steps set the image, the command, what a revision
    # is told and the traffic.
    ignore_changes = [
      client,
      client_version,
      template[0].containers[0].args,
      template[0].containers[0].env,
      template[0].containers[0].image,
      template[0].containers[0].volume_mounts,
      template[0].labels,
      template[0].revision,
      template[0].volumes,
      traffic,
    ]
  }

  depends_on = [google_project_service.api, google_project_service.iap]
}

# IAP's agent may call the service, on that service alone: with the invoker check on, nothing else
# can (the pipeline's own calls pass through IAP too).
resource "google_cloud_run_v2_service_iam_member" "iap_invokes_master" {
  count = var.identity ? 1 : 0

  project  = var.project_id
  location = var.region
  name     = google_cloud_run_v2_service.master[0].name
  role     = "roles/run.invoker"
  member   = google_project_service_identity.iap[0].member

  depends_on = [time_sleep.iap_identity_settles]
}

# The pipeline's check through IAP (cloud/deploy/steps/lib.sh, authorization). The project's Owner
# role, which the pipeline holds, does not pass IAP: it has no iap.webServiceVersions.accessViaIAP,
# which only "IAP-secured Web App User" holds (read from the two roles, 2026-12-17). So the pipeline
# is granted that role, on this service alone.
resource "google_iap_web_cloud_run_service_iam_member" "pipeline_through_iap" {
  count = var.identity ? 1 : 0

  project                = data.google_project.master[0].number
  location               = var.region
  cloud_run_service_name = google_cloud_run_v2_service.master[0].name
  role                   = "roles/iap.httpsResourceAccessor"
  member                 = "serviceAccount:${local.pipeline}"
}

# With Google's managed OAuth client, IAP takes no identity token of a service account's but one
# whose audience is a client on an allow-list (or a client of one's own); it does take a JWT the
# account signs itself, with the service's address as its audience. The Owner role has no
# iam.serviceAccounts.signJwt, so the pipeline may sign as itself, on its own account alone.
resource "google_service_account_iam_member" "pipeline_signs_as_itself" {
  count = var.identity ? 1 : 0

  service_account_id = "projects/${var.project_id}/serviceAccounts/${local.pipeline}"
  role               = "roles/iam.serviceAccountTokenCreator"
  member             = "serviceAccount:${local.pipeline}"
}

locals {
  # What each service's revisions are told (the `settings` output): those that sign in to the
  # database, as database.tf has it, and the master tool its environment alone.
  service_settings = merge(
    local.program_settings,
    var.identity ? { master = { INFERNO_ENVIRONMENT = var.environment } } : {},
  )

  # The pipeline's identity, which infra/bootstrap/bootstrap.sh makes (PIPELINE_NAME) and this
  # configuration never declares.
  pipeline = "pipeline@${var.project_id}.iam.gserviceaccount.com"
}
