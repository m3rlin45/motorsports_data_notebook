# The job runner (#434 B8): what the service does on its own, by the hour. Behind production's
# switch like the rest of what #434 adds (var.identity; sign_in.tf): with the switch off there is
# no job, no scheduler and no account for either in the plan.
#
#   Cloud Scheduler (jobs-hourly)  --POST, as jobs-scheduler-->  Cloud Run job "jobs"  --as jobrunner-->  the database
#
# Today a run is the sweep of the account tables (cloud/Data/SystemSql.cs). The job runs the code
# the environment serves: a run's scheduled step gives it the run's image once the services serve
# it (cloud/deploy/steps/scheduled.sh), after the migrate step has given its role its grants.
# Until a run has done that the job is Google's sample job, which prints and ends and opens no
# database, so the hours before the first image touch nothing.

resource "google_project_service" "scheduler" {
  count = var.identity ? 1 : 0

  project = var.project_id
  service = "cloudscheduler.googleapis.com"

  disable_on_destroy = false
}

resource "google_project_service_identity" "scheduler" {
  provider = google-beta
  count    = var.identity ? 1 : 0

  project = var.project_id
  service = "cloudscheduler.googleapis.com"

  depends_on = [google_project_service.scheduler]
}

resource "time_sleep" "scheduler_identity_settles" {
  count = var.identity ? 1 : 0

  create_duration = "120s"

  depends_on = [google_project_service_identity.scheduler]
}

resource "google_service_account" "jobrunner" {
  count = var.identity ? 1 : 0

  project      = var.project_id
  account_id   = "jobrunner"
  display_name = "The job runner: sweeps the account tables"
}

resource "google_service_account" "jobs_scheduler" {
  count = var.identity ? 1 : 0

  project      = var.project_id
  account_id   = "jobs-scheduler"
  display_name = "Starts the job runner every hour (no other role)"
}

resource "google_cloud_run_v2_job" "jobs" {
  count = var.identity ? 1 : 0

  project  = var.project_id
  location = var.region
  name     = "jobs"

  deletion_protection = false

  template {
    task_count  = 1
    parallelism = 1

    template {
      service_account = google_service_account.jobrunner[0].email

      max_retries = 0
      timeout     = "600s"

      containers {
        image = "us-docker.pkg.dev/cloudrun/container/job"

        resources {
          limits = {
            cpu    = "1"
            memory = "512Mi"
          }
        }

        dynamic "env" {
          for_each = local.service_settings["jobs"]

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

resource "google_cloud_run_v2_job_iam_member" "scheduler_starts_jobs" {
  count = var.identity ? 1 : 0

  project  = var.project_id
  location = var.region
  name     = google_cloud_run_v2_job.jobs[0].name
  role     = "roles/run.invoker"
  member   = google_service_account.jobs_scheduler[0].member
}

resource "google_cloud_scheduler_job" "jobs_hourly" {
  count = var.identity ? 1 : 0

  project     = var.project_id
  region      = var.region
  name        = "jobs-hourly"
  description = "Starts the job runner (the Cloud Run job \"jobs\")."
  schedule    = "7 * * * *"
  time_zone   = "Asia/Tokyo"

  http_target {
    http_method = "POST"
    uri         = "https://run.googleapis.com/v2/projects/${var.project_id}/locations/${var.region}/jobs/${google_cloud_run_v2_job.jobs[0].name}:run"

    oauth_token {
      service_account_email = google_service_account.jobs_scheduler[0].email
      scope                 = "https://www.googleapis.com/auth/cloud-platform"
    }
  }

  depends_on = [
    google_project_service.scheduler,
    time_sleep.scheduler_identity_settles,
    google_cloud_run_v2_job_iam_member.scheduler_starts_jobs,
  ]
}
