# What #434 adds to an environment, all of it behind one switch (var.identity; #433, ruling 57).
#
# Today that is the sign-in service and the Hosting site in front of it (#434 B2, B10). With the
# switch off nothing in this file exists: it is absent from the plan, not declared and disabled,
# so a second plan stays clean, and the run takes no step for it (the module's `services` and
# `sites` outputs are what the steps read).
#
# The service and the site have the shapes of the web server's and of its site (main.tf).

# The sign-in service runs as an account of its own. It has no roles but the two that let it sign
# in to the database (database.tf); its right to send mail comes with mail.
resource "google_service_account" "sign_in" {
  count = var.identity ? 1 : 0

  project      = var.project_id
  account_id   = "signin"
  display_name = "The sign-in service (no roles)"
}

resource "google_cloud_run_v2_service" "sign_in" {
  count = var.identity ? 1 : 0

  project  = var.project_id
  location = var.region
  name     = "signin"

  # Open to the public, as the web server is, by the same switch (main.tf).
  ingress              = "INGRESS_TRAFFIC_ALL"
  invoker_iam_disabled = true

  # The service holds nothing; the pipeline's identity may replace it.
  deletion_protection = false

  template {
    service_account = google_service_account.sign_in[0].email

    scaling {
      min_instance_count = 0
      max_instance_count = 2
    }

    containers {
      # Google's sample container, until the first run of the pipeline deploys the image and the
      # command that makes it the sign-in service (see ignore_changes).
      image = "us-docker.pkg.dev/cloudrun/container/hello"

      resources {
        limits = {
          cpu    = "1"
          memory = "512Mi"
        }
        cpu_idle          = true
        startup_cpu_boost = true
      }

      # Where the environment has a database: which, and as whom (database.tf).
      dynamic "env" {
        for_each = merge(local.database_settings, { for name, user in local.database_users : "DATABASE_USER" => user if name == "signin" })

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

# The sign-in host's site. A site's id is one name among every Firebase project there is and
# cannot be changed afterwards; it answers at <project>-auth.web.app. What it serves is
# cloud/signin_web/ and its rule in cloud/firebase.json, released by the pipeline.
resource "google_firebase_hosting_site" "sign_in" {
  provider = google-beta
  count    = var.identity ? 1 : 0

  project = var.project_id
  site_id = "${var.project_id}-auth"

  depends_on = [google_firebase_project.this]
}

resource "google_firebase_hosting_custom_domain" "sign_in" {
  provider = google-beta
  for_each = { for domain in var.sign_in_domains : domain.name => domain if var.identity }

  project         = var.project_id
  site_id         = google_firebase_hosting_site.sign_in[0].site_id
  custom_domain   = each.value.name
  redirect_target = each.value.redirect_target

  # The DNS records are made by the owner, later; an apply does not wait for them.
  wait_dns_verification = false
}
