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

  disable_on_destroy = false
}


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


resource "google_service_account" "server" {
  project      = var.project_id
  account_id   = "server"
  display_name = "The cloud server (no roles)"
}

resource "google_cloud_run_v2_service" "server" {
  project  = var.project_id
  location = var.region
  name     = "server"

  ingress              = "INGRESS_TRAFFIC_ALL"
  invoker_iam_disabled = true

  deletion_protection = false

  template {
    service_account = google_service_account.server.email

    scaling {
      min_instance_count = 0
      max_instance_count = 2
    }

    containers {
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
    # The deploy steps set the image, the command it is started with and the traffic (and gcloud
    # stamps its name on what it touches); an apply must not undo a deploy or a rollback (#435 C8).
    # They also set what a revision is told of the database and its socket to it (the `settings`
    # output): a deploy names its revision, and Cloud Run refuses a change to the service's
    # template that carries that name with other settings, so an apply cannot add them (found in
    # staging, 2026-12-10).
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

  depends_on = [google_project_service.api]
}


locals {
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

  wait_dns_verification = false
}
