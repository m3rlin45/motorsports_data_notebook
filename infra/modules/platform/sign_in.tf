# What #434 adds to an environment, all of it behind one switch (var.identity; #433, ruling 57).
#
# Today that is the sign-in service, the Hosting site in front of it and the operator's commands
# (#434 B2, B9, B10). With the switch off nothing in this file exists: it is absent from the plan,
# not declared and disabled, so a second plan stays clean, and the run takes no step for it (the
# module's `services`, `sites` and `commands` outputs are what the steps read).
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

    }
  }

  lifecycle {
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

# The operator's commands (#434 B9, B10): programs of the sign-in service's code, each a Cloud Run
# job of the one image under the service's own account and database login, so that memberships
# keep one writer (#433, ruling 70). The owner starts one by a script under their Google login
# (infra/bootstrap/make_team.sh) until the master tool exists, giving it its arguments; the
# execution keeps them, which is where the owner's address stays (#434 B9). A run gives each job
# its image and its command once the services serve that image (cloud/deploy/steps/commands.sh);
# nothing starts one by itself.
resource "google_cloud_run_v2_job" "command" {
  for_each = var.identity ? toset(["make-team"]) : toset([])

  project  = var.project_id
  location = var.region
  name     = each.key

  # The job holds nothing; the pipeline's identity may replace it.
  deletion_protection = false

  template {
    template {
      service_account = google_service_account.sign_in[0].email

      # A command that failed is not run again by itself: it is one transaction, and its refusal
      # is for the person who started it to read.
      max_retries = 0
      timeout     = "300s"

      containers {
        # Google's sample job, until a run sets the image and the command (see ignore_changes).
        image = "us-docker.pkg.dev/cloudrun/container/job"

        resources {
          limits = {
            cpu    = "1"
            memory = "512Mi"
          }
        }

        # The database, the sign-in service's login, and the environment's name: the command
        # writes the invitation's link to its log in staging alone (cloud/SignIn/MakeTeamCommand.cs).
        dynamic "env" {
          for_each = local.program_settings["signin"]

          content {
            name  = env.key
            value = env.value
          }
        }

        volume_mounts {
          name       = "cloudsql"
          mount_path = "/cloudsql"
        }
      }

      volumes {
        name = "cloudsql"

        cloud_sql_instance {
          instances = [google_sql_database_instance.main[0].connection_name]
        }
      }
    }
  }

  lifecycle {
    ignore_changes = [
      client,
      client_version,
      template[0].template[0].containers[0].args,
      template[0].template[0].containers[0].image,
      template[0].labels,
    ]
  }

  depends_on = [
    google_project_service.api,
    google_project_iam_member.database_access,
    google_sql_user.login,
  ]
}
