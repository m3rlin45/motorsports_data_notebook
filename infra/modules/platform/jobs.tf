# The job runner (#434 B8): what the service does on its own, by the hour. Behind production's
# switch like the rest of what #434 adds (var.identity; sign_in.tf): with the switch off there is
# no job, no scheduler and no account for either in the plan.
#
#   Cloud Scheduler (jobs-hourly)  --POST, as jobs-scheduler-->  Cloud Run job "jobs"  --as jobrunner-->  the database
#
# A run is the sweep of the account tables, then the purge of the teams whose 14 days are over,
# whose every team purged has its entry in the ledger first (ledger.tf; cloud/Data/SystemSql.cs,
# Ledger.cs). The job runs the code
# the environment serves: a run's scheduled step gives it the run's image once the services serve
# it (cloud/deploy/steps/scheduled.sh), after the migrate step has given its role its grants.
# Until a run has done that the job is Google's sample job, which prints and ends and opens no
# database, so the hours before the first image touch nothing.

# The API is switched on with the job, not for every environment (main.tf's list is). Cloud
# Scheduler's own identity, which mints the token a job is started with, is asked for by name:
# turning an API on does not make it at once (off_switch.tf).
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

# A new identity's role takes some minutes to be honoured (off_switch.tf, staging's first apply):
# the scheduler's job is made once it has. The wait happens once, when the identity is made.
resource "time_sleep" "scheduler_identity_settles" {
  count = var.identity ? 1 : 0

  create_duration = "120s"

  depends_on = [google_project_service_identity.scheduler]
}

# The account the job runs as, and signs in to the database as (database.tf's list): it holds the
# database's two rules and nothing else; what it may do inside is system_role's
# (cloud/Schema/Policies.cs).
resource "google_service_account" "jobrunner" {
  count = var.identity ? 1 : 0

  project      = var.project_id
  account_id   = "jobrunner"
  display_name = "The job runner: sweeps the account tables, purges deleted teams"
}

# The account Cloud Scheduler starts the job as: it may start that one job and do nothing else.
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

  # The job holds nothing; the pipeline's identity may replace it.
  deletion_protection = false

  template {
    # One task at a time: two runs at once are harmless (each deletion finds its row or does
    # not), but one run is all the login's connection limit allows.
    task_count  = 1
    parallelism = 1

    template {
      service_account = google_service_account.jobrunner[0].email

      # A run that failed is not run again by itself: the next hour is the retry.
      max_retries = 0
      timeout     = "600s"

      containers {
        # Google's sample job, until a run sets the image and the command (see ignore_changes).
        image = "us-docker.pkg.dev/cloudrun/container/job"

        resources {
          limits = {
            cpu    = "1"
            memory = "512Mi"
          }
        }

        # The database, the job runner's login and the environment's name.
        dynamic "env" {
          for_each = local.program_settings["jobs"]

          content {
            name  = env.key
            value = env.value
          }
        }

        # The ledger's bucket, which the purge writes a team's entry to before it deletes the team
        # (cloud/Data/Ledger.cs); and nothing else.
        env {
          name  = "INFERNO_LEDGER"
          value = google_storage_bucket.ledger[0].name
        }

        # The operator's log (operator_log.tf), where the purge writes the ending of a break-glass
        # still live in a team it purges, as the operator's own end does; and nothing else.
        env {
          name  = "INFERNO_OPERATOR_LOG"
          value = google_storage_bucket.operator_log[0].name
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
    google_storage_bucket_iam_member.jobrunner_writes_ledger,
    google_storage_bucket_iam_member.jobrunner_writes_operator_log,
  ]
}

# The job runner's account may add an entry to the ledger, on that bucket alone, and do nothing
# else there: it neither reads, replaces nor deletes one (an upload of a name that is there already
# is answered 412, which the purge reads as written by an earlier run).
resource "google_storage_bucket_iam_member" "jobrunner_writes_ledger" {
  count = var.identity ? 1 : 0

  bucket = google_storage_bucket.ledger[0].name
  role   = "roles/storage.objectCreator"
  member = google_service_account.jobrunner[0].member
}

# The job runner's account may add an entry to the operator's log, on that bucket alone, as the
# sign-in service's may: the ending of a break-glass its purge ends. It neither reads, replaces nor
# deletes one.
resource "google_storage_bucket_iam_member" "jobrunner_writes_operator_log" {
  count = var.identity ? 1 : 0

  bucket = google_storage_bucket.operator_log[0].name
  role   = "roles/storage.objectCreator"
  member = google_service_account.jobrunner[0].member
}

# The scheduler's account may start the job, on that job alone.
resource "google_cloud_run_v2_job_iam_member" "scheduler_starts_jobs" {
  count = var.identity ? 1 : 0

  project  = var.project_id
  location = var.region
  name     = google_cloud_run_v2_job.jobs[0].name
  role     = "roles/run.invoker"
  member   = google_service_account.jobs_scheduler[0].member
}

# Every hour, at seven minutes past (Tokyo; the hour is the same everywhere but for the name):
# the Cloud Run Admin API's :run, with a token of the scheduler's account. Not tried again: the
# next hour is the retry, and a run that failed says why in the job's log. That is Cloud
# Scheduler's own default (a retry count and a longest retry time of 0), so no retry_config is
# written: the API keeps none that is all defaults, and one written here was a change in every
# plan after the apply.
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
