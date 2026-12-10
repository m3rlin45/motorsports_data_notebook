# Everything inside an environment's server project that the first deploy needs (#449).
#
# What the pipeline cannot make for itself is made once by infra/bootstrap/bootstrap.sh and is
# never declared here: the project, the state bucket, the pipeline's identity and its role, the
# link by which GitHub Actions proves itself, the topic and the trigger that start a run.
#
# Every access rule here is one member of one role, added beside whatever else is there. Nothing
# here is authoritative over a whole policy: a rule of that kind would remove the pipeline's own
# role, which the bootstrap made.

locals {
  apis = [
    "artifactregistry.googleapis.com",
    "firebase.googleapis.com",
    "firebasehosting.googleapis.com",
    "run.googleapis.com",
  ]
}

resource "google_project_service" "api" {
  for_each = toset(local.apis)

  project = var.project_id
  service = each.value

  # An API is never switched off by removing it from the list: that is done by hand, knowingly.
  disable_on_destroy = false
}

# --- The image repository ---------------------------------------------------------------------

resource "google_artifact_registry_repository" "images" {
  project       = var.project_id
  location      = var.region
  repository_id = "images"
  format        = "DOCKER"
  description   = "The server's images, one per commit of master, tagged by the commit."

  depends_on = [google_project_service.api]
}

resource "google_artifact_registry_repository_iam_member" "reader" {
  for_each = toset(var.image_readers)

  project    = var.project_id
  location   = google_artifact_registry_repository.images.location
  repository = google_artifact_registry_repository.images.name
  role       = "roles/artifactregistry.reader"
  member     = each.value
}

# --- The service ------------------------------------------------------------------------------

# The service runs as an account of its own (#449 A1). It has no roles but, where the environment
# has a database, the two that let it sign in there (database.tf).
resource "google_service_account" "server" {
  project      = var.project_id
  account_id   = "server"
  display_name = "The cloud server (no roles)"
}

resource "google_cloud_run_v2_service" "server" {
  project  = var.project_id
  location = var.region
  name     = "server"

  # Open to the public (#449 A1). The invoker check is off, in place of a grant to allUsers,
  # so that it does not depend on the Organization allowing a public member in a policy
  # (#435, decision 8). The run.app address stays reachable beside Hosting (#435 C4).
  ingress              = "INGRESS_TRAFFIC_ALL"
  invoker_iam_disabled = true

  # The service holds nothing; the pipeline's identity may replace it.
  deletion_protection = false

  template {
    service_account = google_service_account.server.email

    # Scales to zero, two instances at most (#435 C5).
    scaling {
      min_instance_count = 0
      max_instance_count = 2
    }

    containers {
      # Google's sample container, until the first run of the pipeline deploys an image of ours.
      # The pipeline sets the image from then on, and the command that makes it this service
      # (see ignore_changes).
      image = "us-docker.pkg.dev/cloudrun/container/hello"

      resources {
        limits = {
          cpu    = "1"
          memory = "512Mi"
        }
        # Billed while a request is being answered, not while idle.
        cpu_idle          = true
        startup_cpu_boost = true
      }

      # Where the environment has a database: which, and as whom (database.tf).
      dynamic "env" {
        for_each = merge(local.database_settings, { for name, user in local.database_users : "DATABASE_USER" => user if name == "server" })

        content {
          name  = env.key
          value = env.value
        }
      }

      dynamic "volume_mounts" {
        for_each = google_sql_database_instance.main

        content {
          name       = "cloudsql"
          mount_path = "/cloudsql"
        }
      }
    }

    # Cloud Run's own socket to the instance, which is Google's proxy.
    dynamic "volumes" {
      for_each = google_sql_database_instance.main

      content {
        name = "cloudsql"

        cloud_sql_instance {
          instances = [volumes.value.connection_name]
        }
      }
    }
  }

  lifecycle {
    # The deploy steps set the image, the command it is started with and the traffic (and gcloud
    # stamps its name on what it touches); an apply must not undo a deploy or a rollback (#435 C8).
    ignore_changes = [
      client,
      client_version,
      template[0].containers[0].args,
      template[0].containers[0].image,
      template[0].labels,
      template[0].revision,
      traffic,
    ]
  }

  depends_on = [google_project_service.api]
}

# --- Firebase Hosting, in front of the service --------------------------------------------------

locals {
  # Every Hosting site the environment has, by the service it is in front of. The pipeline's
  # hosting step releases each one, and the off switch disables them all together.
  sites = merge(
    { server = google_firebase_hosting_site.site.site_id },
    { for site in google_firebase_hosting_site.sign_in : "signin" => site.site_id },
  )
}

resource "google_firebase_project" "this" {
  provider = google-beta
  project  = var.project_id

  depends_on = [google_project_service.api]
}

# The project's default site: its id is the project's id, and it answers at <project>.web.app.
# What it serves (the root page, and the one rule that passes every other path to the service) is
# cloud/web/ and cloud/firebase.json, released by the pipeline: a release declared here could
# carry the rule but not the page's files.
resource "google_firebase_hosting_site" "site" {
  provider = google-beta
  project  = var.project_id
  site_id  = var.project_id

  depends_on = [google_firebase_project.this]
}

resource "google_firebase_hosting_custom_domain" "domain" {
  provider = google-beta
  for_each = { for domain in var.hosting_domains : domain.name => domain }

  project         = var.project_id
  site_id         = google_firebase_hosting_site.site.site_id
  custom_domain   = each.value.name
  redirect_target = each.value.redirect_target

  # The DNS records are made by the owner, later (#449 A3); an apply does not wait for them.
  wait_dns_verification = false
}
