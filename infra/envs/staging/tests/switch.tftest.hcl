# Staging has everything #434 adds (#433, ruling 57), checked without Google Cloud: the providers
# are stand-ins, so a plan is made from the configuration alone. `tofu test`, in this folder.
# Production's side of the switch is infra/envs/production/tests/switch.tftest.hcl.

mock_provider "google" {
  mock_resource "google_service_account" {
    defaults = {
      email  = "account@project.iam.gserviceaccount.com"
      member = "serviceAccount:account@project.iam.gserviceaccount.com"
    }
  }
  mock_data "google_project" {
    defaults = {
      number = "123456789012"
    }
  }
}
mock_provider "google-beta" {
  mock_resource "google_project_service_identity" {
    defaults = {
      email  = "service-123456789012@gcp-sa-example.iam.gserviceaccount.com"
      member = "serviceAccount:service-123456789012@gcp-sa-example.iam.gserviceaccount.com"
    }
  }
}
mock_provider "time" {}

run "staging_has_the_sign_in_host" {
  command = plan

  assert {
    condition     = output.services == "server signin master parser worker"
    error_message = "Staging's run would not deploy the web server, the sign-in service, the master tool, the parser and the import worker, the parser before the worker that calls it."
  }

  assert {
    condition     = output.private == "parser worker"
    error_message = "Staging's run would not prove that the parser and the import worker refuse a stranger."
  }

  assert {
    condition     = output.iap == "master"
    error_message = "Staging's run would not ask the master tool through IAP, or would ask another service so."
  }

  assert {
    condition     = output.sites == "server=inferno-racing-staging signin=inferno-racing-staging-auth"
    error_message = "Staging's run would not release the main site and the sign-in host's."
  }

  assert {
    condition = (
      length(split(" ", output.settings)) == 4
      && startswith(split(" ", output.settings)[3], "worker=DATABASE_INSTANCE=")
      && startswith(split(" ", output.settings)[2], "master=DATABASE_INSTANCE=")
      && !strcontains(split(" ", output.settings)[2], "MAIL_KEY_SECRET=")
      && alltrue([for entry in split(" ", output.settings) : strcontains("${entry},", "INFERNO_ENVIRONMENT=staging,")])
    )
    error_message = "Staging's services would not be told that they are staging's."
  }

  assert {
    condition = (
      startswith(split(" ", output.settings)[0], "server=") && !strcontains(split(" ", output.settings)[0], "MAIL_KEY_SECRET=")
      && startswith(split(" ", output.settings)[1], "signin=")
      && endswith(split(" ", output.settings)[1], ",MAIL_KEY_SECRET=projects/inferno-racing-staging/secrets/resend-api-key")
    )
    error_message = "Staging's sign-in service would not be told where the mail key is kept, or the web server would."
  }

  assert {
    condition = (
      module.platform.mail_key_secret == "projects/inferno-racing-staging/secrets/resend-api-key"
      && endswith(split(" ", output.settings)[1], ",MAIL_KEY_SECRET=${module.platform.mail_key_secret}")
    )
    error_message = "Staging's sign-in service would be told of a mail key's secret that is not the environment's slot, or there is no slot."
  }

  assert {
    condition     = output.commands == "break-glass make-team operator-action prove-mail support-person"
    error_message = "Staging must configure the break-glass, make-team, operator-action, temporary prove-mail and support-person jobs."
  }

  assert {
    condition     = output.scheduled == "jobs"
    error_message = "Staging's run would not give the job runner its image."
  }

  assert {
    condition = (
      module.platform.raw_bucket == "inferno-racing-staging-raw"
      && strcontains("${split(" ", output.settings)[0]},", ",INFERNO_RAW_BUCKET=${module.platform.raw_bucket},")
      && strcontains("${split(" ", output.settings)[1]},", ",INFERNO_RAW_BUCKET=${module.platform.raw_bucket},")
      && !strcontains(split(" ", output.settings)[2], "INFERNO_RAW_BUCKET=")
    )
    error_message = "Staging must enable browser uploads and upload helpers using the raw bucket."
  }
}

run "the_job_runner_runs_hourly_as_itself" {
  command = plan

  module {
    source = "../../modules/platform"
  }

  variables {
    project_id  = "example"
    environment = "staging"
    identity    = true
  }

  override_resource {
    target = google_service_account.jobrunner
    values = {
      email  = "jobrunner@example.iam.gserviceaccount.com"
      member = "serviceAccount:jobrunner@example.iam.gserviceaccount.com"
    }
  }

  override_resource {
    target = google_service_account.jobs_scheduler
    values = {
      email  = "jobs-scheduler@example.iam.gserviceaccount.com"
      member = "serviceAccount:jobs-scheduler@example.iam.gserviceaccount.com"
    }
  }

  assert {
    condition = (
      length(google_cloud_run_v2_job.jobs) == 1
      && google_cloud_run_v2_job.jobs[0].name == "jobs"
      && google_cloud_run_v2_job.jobs[0].template[0].template[0].service_account == "jobrunner@example.iam.gserviceaccount.com"
    )
    error_message = "The job runner is not one job, \"jobs\", under the runner's account."
  }

  assert {
    condition = {
      for variable in google_cloud_run_v2_job.jobs[0].template[0].template[0].containers[0].env : variable.name => variable.value
      } == {
      DATABASE_INSTANCE       = google_sql_database_instance.main[0].connection_name
      DATABASE_NAME           = "inferno"
      DATABASE_USER           = "jobrunner@example.iam"
      INFERNO_ENTERED_PROJECT = "example"
      INFERNO_ENVIRONMENT     = "staging"
      INFERNO_IMPORTS         = google_cloud_tasks_queue.imports[0].id
    }
    error_message = "The job runner is not told the database, its own login, the environment, the entered project and the import queue, and nothing else."
  }

  assert {
    condition = (
      one(google_cloud_run_v2_job.jobs[0].template[0].template[0].volumes[*].cloud_sql_instance[0].instances[0]) == google_sql_database_instance.main[0].connection_name
      && google_cloud_run_v2_job.jobs[0].template[0].template[0].containers[0].volume_mounts[0].mount_path == "/cloudsql"
    )
    error_message = "The job runner does not reach the database by Cloud Run's Cloud SQL socket."
  }

  assert {
    condition = (
      google_cloud_run_v2_job.jobs[0].template[0].template[0].containers[0].image == "us-docker.pkg.dev/cloudrun/container/job"
      && google_cloud_run_v2_job.jobs[0].template[0].template[0].containers[0].args == null
    )
    error_message = "Before a run gives it its image, the job runner would run something other than Google's sample job."
  }

  assert {
    condition = (
      google_cloud_run_v2_job.jobs[0].template[0].template[0].max_retries == 0
      && google_cloud_run_v2_job.jobs[0].template[0].task_count == 1
      && google_cloud_run_v2_job.jobs[0].template[0].parallelism == 1
    )
    error_message = "The job runner would run as several tasks, or a failed run would be run again by itself."
  }

  assert {
    condition = toset([
      for rule in google_project_iam_member.database_access : rule.role if rule.member == "serviceAccount:jobrunner@example.iam.gserviceaccount.com"
    ]) == toset(["roles/cloudsql.client", "roles/cloudsql.instanceUser"])
    error_message = "The job runner's account does not hold the database's two rules, or holds another project-wide role."
  }

  assert {
    condition = (
      google_cloud_run_v2_job_iam_member.scheduler_starts_jobs[0].name == "jobs"
      && google_cloud_run_v2_job_iam_member.scheduler_starts_jobs[0].role == "roles/run.invoker"
      && google_cloud_run_v2_job_iam_member.scheduler_starts_jobs[0].member == "serviceAccount:jobs-scheduler@example.iam.gserviceaccount.com"
      && length([for rule in google_project_iam_member.database_access : rule if strcontains(rule.member, "jobs-scheduler@")]) == 0
    )
    error_message = "The scheduler's account may not start the job runner on that job alone, or holds a project-wide role."
  }

  assert {
    condition = (
      google_project_service.scheduler[0].service == "cloudscheduler.googleapis.com"
      && !google_project_service.scheduler[0].disable_on_destroy
      && google_project_service_identity.scheduler[0].service == "cloudscheduler.googleapis.com"
    )
    error_message = "Cloud Scheduler's API is not turned on, or its identity is not asked for, or the API would be turned off with the switch."
  }

  assert {
    condition     = google_cloud_run_v2_service.sign_in[0].template[0].scaling[0].max_instance_count == 2
    error_message = "The sign-in instance cap changed. Recheck how many ceremonies a sweep needs to delete between runs."
  }

  assert {
    condition = (
      google_cloud_scheduler_job.jobs_hourly[0].schedule == "7 * * * *"
      && google_cloud_scheduler_job.jobs_hourly[0].time_zone == "Asia/Tokyo"
      && length(google_cloud_scheduler_job.jobs_hourly[0].retry_config) == 0
      && google_cloud_scheduler_job.jobs_hourly[0].http_target[0].http_method == "POST"
      && google_cloud_scheduler_job.jobs_hourly[0].http_target[0].uri == "https://run.googleapis.com/v2/projects/example/locations/asia-northeast1/jobs/jobs:run"
      && google_cloud_scheduler_job.jobs_hourly[0].http_target[0].oauth_token[0].service_account_email == "jobs-scheduler@example.iam.gserviceaccount.com"
    )
    error_message = "The job runner is not started every hour, once, by the Cloud Run Admin API as the scheduler's account."
  }
}

run "the_owner_hears_when_the_job_runner_stops" {
  command = plan

  module {
    source = "../../modules/platform"
  }

  variables {
    project_id  = "example"
    environment = "staging"
    identity    = true
  }

  assert {
    condition = (
      length(google_monitoring_alert_policy.jobs_failed) == 1
      && one(google_monitoring_alert_policy.jobs_failed[0].conditions[0].condition_threshold[*].filter) == "resource.type = \"cloud_run_job\" AND resource.labels.job_name = \"jobs\" AND metric.type = \"run.googleapis.com/job/completed_execution_count\" AND metric.labels.result = \"failed\""
      && one(google_monitoring_alert_policy.jobs_failed[0].conditions[0].condition_threshold[*].comparison) == "COMPARISON_GT"
      && one(google_monitoring_alert_policy.jobs_failed[0].conditions[0].condition_threshold[*].threshold_value) == 0
      && one(google_monitoring_alert_policy.jobs_failed[0].conditions[0].condition_threshold[*].duration) == "0s"
      && one(google_monitoring_alert_policy.jobs_failed[0].conditions[0].condition_threshold[0].aggregations[*].alignment_period) == "7200s"
      && one(google_monitoring_alert_policy.jobs_failed[0].conditions[0].condition_threshold[0].aggregations[*].per_series_aligner) == "ALIGN_SUM"
    )
    error_message = "The job runner's failure alert does not open at the first failed execution of the job \"jobs\", counted over two hours."
  }

  assert {
    condition = (
      length(google_monitoring_alert_policy.jobs_absent) == 1
      && one(google_monitoring_alert_policy.jobs_absent[0].conditions[0].condition_absent[*].filter) == "resource.type = \"cloud_run_job\" AND resource.labels.job_name = \"jobs\" AND metric.type = \"run.googleapis.com/job/completed_execution_count\""
      && one(google_monitoring_alert_policy.jobs_absent[0].conditions[0].condition_absent[*].duration) == "12600s"
      && one(google_monitoring_alert_policy.jobs_absent[0].conditions[0].condition_absent[0].aggregations[*].cross_series_reducer) == "REDUCE_SUM"
      && one(google_monitoring_alert_policy.jobs_absent[0].conditions[0].condition_absent[0].aggregations[*].alignment_period) == "300s"
    )
    error_message = "The job runner's absence alert does not open when no execution of \"jobs\", of either result together, has finished for three and a half hours."
  }

  assert {
    condition = (
      one(google_monitoring_alert_policy.jobs_failed[0].alert_strategy[*].notification_prompts) == tolist(["OPENED"])
      && one(google_monitoring_alert_policy.jobs_absent[0].alert_strategy[*].notification_prompts) == tolist(["OPENED"])
    )
    error_message = "An alert of the job runner mails more than once an incident."
  }

  assert {
    condition     = one(google_monitoring_alert_policy.jobs_failed[0].alert_strategy[*].auto_close) == "1800s"
    error_message = "The job runner's failure alert does not close half an hour after its series stops, so a second failure could mail nobody."
  }

  assert {
    condition = (
      length(google_monitoring_alert_policy.jobs_failed[0].notification_channels) == 0
      && length(google_monitoring_alert_policy.jobs_absent[0].notification_channels) == 0
    )
    error_message = "An alert of the job runner declares a channel: the owner's address would be in the plan and the state."
  }

  assert {
    condition = (
      google_monitoring_alert_policy.jobs_failed[0].user_labels == tomap({ mails = "owner" })
      && google_monitoring_alert_policy.jobs_absent[0].user_labels == tomap({ mails = "owner" })
    )
    error_message = "An alert of the job runner lacks the label infra/bootstrap/owner_alerts.sh finds it by."
  }

  assert {
    condition = (
      strcontains(one(google_monitoring_alert_policy.jobs_failed[0].documentation[*].content), "gcloud run jobs executions list --job=jobs --region=asia-northeast1 --project=example")
      && strcontains(one(google_monitoring_alert_policy.jobs_absent[0].documentation[*].content), "gcloud scheduler jobs describe jobs-hourly --location=asia-northeast1 --project=example")
      && one(google_monitoring_alert_policy.jobs_failed[0].documentation[*].subject) == "staging: the job runner failed"
      && one(google_monitoring_alert_policy.jobs_absent[0].documentation[*].subject) == "staging: the job runner has not run"
    )
    error_message = "A mail of the job runner's alerts does not say the environment and where to look."
  }
}

run "the_operators_commands_are_the_sign_in_services" {
  command = plan

  module {
    source = "../../modules/platform"
  }

  variables {
    project_id  = "example"
    environment = "staging"
    identity    = true
  }

  assert {
    condition     = keys(google_cloud_run_v2_job.command) == ["break-glass", "make-team", "operator-action", "prove-mail", "support-person"]
    error_message = "The operator's commands are not break-glass, make-team, operator-action, support-person and prove-mail (TEMPORARY)."
  }

  assert {
    condition     = alltrue([for job in google_cloud_run_v2_job.command : job.template[0].template[0].service_account == google_service_account.sign_in[0].email])
    error_message = "An operator's command does not run as the sign-in service's account."
  }

  assert {
    condition = alltrue([
      for job in google_cloud_run_v2_job.command : {
        for variable in job.template[0].template[0].containers[0].env : variable.name => variable.value
        } == {
        DATABASE_INSTANCE    = google_sql_database_instance.main[0].connection_name
        DATABASE_NAME        = "inferno"
        DATABASE_USER        = trimsuffix(google_service_account.sign_in[0].email, ".gserviceaccount.com")
        INFERNO_ENVIRONMENT  = "staging"
        INFERNO_OPERATOR_LOG = "example-operator-log"
        MAIL_KEY_SECRET      = "projects/example/secrets/resend-api-key"
      }
    ])
    error_message = "An operator's command is not told the database, the sign-in service's login, the environment, where the mail key is kept and the operator's log, and nothing else."
  }

  assert {
    condition = alltrue([
      for job in google_cloud_run_v2_job.command :
      one(job.template[0].template[0].volumes[*].cloud_sql_instance[0].instances[0]) == google_sql_database_instance.main[0].connection_name
      && job.template[0].template[0].containers[0].volume_mounts[0].mount_path == "/cloudsql"
    ])
    error_message = "An operator's command does not reach the database by Cloud Run's Cloud SQL socket."
  }

  assert {
    condition     = alltrue([for job in google_cloud_run_v2_job.command : job.template[0].template[0].max_retries == 0])
    error_message = "A failed operator's command would be run again by itself."
  }
}

# The module with the switch on: mail (#434, slice 5). The key's secret is declared with no
# version (infra/bootstrap/mail_key_test.sh holds every file to that: a test of a plan cannot name
# a resource that is not declared); the sign-in service's account may read it, on that secret alone,
# as one member of one role; the API is on. The program is told where the key is kept and nothing
# of it. The sign-in service's account is given apart here, so that a grant to another is seen.
run "the_mail_key_is_read_by_the_sign_in_service_alone" {
  command = plan

  module {
    source = "../../modules/platform"
  }

  variables {
    project_id  = "example"
    environment = "staging"
    identity    = true
  }

  override_resource {
    target = google_service_account.sign_in
    values = {
      email  = "signin@example.iam.gserviceaccount.com"
      member = "serviceAccount:signin@example.iam.gserviceaccount.com"
    }
  }

  assert {
    condition = (
      length(google_project_service.mail_key) == 1
      && length(google_secret_manager_secret.mail_key) == 1
    )
    error_message = "The mail key's API or secret is not one, at mail_key[0]: staging's addresses would move."
  }

  assert {
    condition     = google_project_service.mail_key[0].service == "secretmanager.googleapis.com" && !google_project_service.mail_key[0].disable_on_destroy
    error_message = "Secret Manager's API is not turned on, or would be turned off with the switch."
  }

  assert {
    condition = (
      google_secret_manager_secret.mail_key[0].project == "example"
      && google_secret_manager_secret.mail_key[0].secret_id == "resend-api-key"
      && length(google_secret_manager_secret.mail_key[0].replication[0].auto) == 1
      && google_secret_manager_secret.mail_key[0].deletion_protection
    )
    error_message = "The mail key's secret is not the project's resend-api-key, replicated by Google and kept from deletion."
  }

  assert {
    condition = (
      length(google_secret_manager_secret_iam_member.sign_in_reads_mail_key) == 1
      && google_secret_manager_secret_iam_member.sign_in_reads_mail_key[0].project == "example"
      && google_secret_manager_secret_iam_member.sign_in_reads_mail_key[0].secret_id == "resend-api-key"
      && google_secret_manager_secret_iam_member.sign_in_reads_mail_key[0].role == "roles/secretmanager.secretAccessor"
      && google_secret_manager_secret_iam_member.sign_in_reads_mail_key[0].member == "serviceAccount:signin@example.iam.gserviceaccount.com"
    )
    error_message = "The sign-in service's account is not granted the secret accessor role on the mail key's secret alone, as one member of one role."
  }

  assert {
    condition = toset([
      for rule in google_project_iam_member.database_access : rule.role if rule.member == "serviceAccount:signin@example.iam.gserviceaccount.com"
    ]) == toset(["roles/cloudsql.client", "roles/cloudsql.instanceUser"])
    error_message = "The sign-in service's account holds a project-wide role beyond reaching the database and signing in to it."
  }

  assert {
    condition = alltrue([
      for rule in concat(values(google_project_iam_member.database_access), [google_project_iam_member.hosting_off, google_project_iam_member.hosting_off_trigger]) :
      !startswith(rule.role, "roles/secretmanager.")
    ])
    error_message = "A project-wide rule gives a right on secrets."
  }

  assert {
    condition = (
      local.program_settings["signin"]["MAIL_KEY_SECRET"] == "projects/example/secrets/resend-api-key"
      && !contains(keys(local.program_settings["server"]), "MAIL_KEY_SECRET")
    )
    error_message = "The sign-in service is not told where the mail key is kept, or the web server is."
  }
}

run "the_slot_asked_for_beside_the_switch_changes_nothing" {
  command = plan

  module {
    source = "../../modules/platform"
  }

  variables {
    project_id  = "example"
    environment = "staging"
    identity    = true
    mail_key    = true
  }

  assert {
    condition = (
      length(google_project_service.mail_key) == 1
      && length(google_secret_manager_secret.mail_key) == 1
      && length(google_secret_manager_secret_iam_member.sign_in_reads_mail_key) == 1
      && google_secret_manager_secret.mail_key[0].secret_id == "resend-api-key"
      && google_secret_manager_secret_iam_member.sign_in_reads_mail_key[0].secret_id == "resend-api-key"
    )
    error_message = "With the slot asked for beside the switch, the API, the secret or the grant is not one, at mail_key[0]."
  }

  assert {
    condition     = local.program_settings["signin"]["MAIL_KEY_SECRET"] == "projects/example/secrets/resend-api-key"
    error_message = "With the slot asked for beside the switch, the sign-in service is not told where the mail key is kept."
  }
}

run "the_off_switch_covers_every_site" {
  command = plan

  module {
    source = "../../modules/platform"
  }

  variables {
    project_id      = "example"
    environment     = "staging"
    identity        = true
    sign_in_domains = [{ name = "auth.example.test" }]
  }

  assert {
    condition     = strcontains(google_workflows_workflow.hosting_off.source_contents, "sites: [\"example\",\"example-auth\"]")
    error_message = "The off switch does not name both sites."
  }

  assert {
    condition     = google_firebase_hosting_custom_domain.sign_in["auth.example.test"].site_id == "example-auth"
    error_message = "The sign-in host's name is not on the sign-in host's site."
  }
}

run "the_database_is_as_declared" {
  command = plan

  module {
    source = "../../modules/platform"
  }

  variables {
    project_id  = "example"
    environment = "staging"
    identity    = true
  }

  assert {
    condition = (
      google_sql_database_instance.main[0].database_version == "POSTGRES_18"
      && google_sql_database_instance.main[0].settings[0].edition == "ENTERPRISE"
      && google_sql_database_instance.main[0].settings[0].tier == "db-f1-micro"
    )
    error_message = "The database is not PostgreSQL 18 on the smallest size, with its edition written out."
  }

  assert {
    condition = (
      google_sql_database_instance.main[0].settings[0].disk_size == 10
      && google_sql_database_instance.main[0].settings[0].disk_autoresize
      && google_sql_database_instance.main[0].settings[0].disk_autoresize_limit == 20
    )
    error_message = "The database must start with 10 GB of storage and grow automatically up to 20 GB."
  }

  assert {
    condition = (
      google_sql_database_instance.main[0].root_password == null
      && google_sql_database_instance.main[0].root_password_wo == null
    )
    error_message = "The database's built-in user is given a password."
  }

  assert {
    condition = (
      google_sql_database_instance.main[0].settings[0].connector_enforcement == "REQUIRED"
      && google_sql_database_instance.main[0].settings[0].ip_configuration[0].ssl_mode == "ENCRYPTED_ONLY"
      && length(google_sql_database_instance.main[0].settings[0].ip_configuration[0].authorized_networks) == 0
    )
    error_message = "The database accepts a connection that does not come through Google's proxy."
  }

  assert {
    condition = {
      for flag in google_sql_database_instance.main[0].settings[0].database_flags : flag.name => flag.value
      } == {
      "cloudsql.iam_authentication"       = "on"
      "log_parameter_max_length"          = "0"
      "log_parameter_max_length_on_error" = "0"
    }
    error_message = "The database's flags are not: sign-in by service account on, statement parameters never logged."
  }

  assert {
    condition = (
      google_sql_database_instance.main[0].deletion_protection
      && google_sql_database_instance.main[0].settings[0].deletion_protection_enabled
      && google_sql_database_instance.main[0].settings[0].backup_configuration[0].enabled
      && google_sql_database_instance.main[0].settings[0].backup_configuration[0].point_in_time_recovery_enabled
    )
    error_message = "The database can be deleted, or has no backups with point-in-time recovery."
  }

  assert {
    condition = alltrue([
      for login in google_sql_user.login :
      login.type == "CLOUD_IAM_SERVICE_ACCOUNT" && login.password == null && login.password_wo == null
    ])
    error_message = "A database login is not a service account, or has a password."
  }

  assert {
    condition = (
      toset(keys(google_sql_user.login)) == toset(["setup", "migrator", "server", "signin", "jobs", "master", "worker"])
      && [for program, login in google_sql_user.login : program if length(login.database_roles) > 0] == ["setup"]
      && tolist(google_sql_user.login["setup"].database_roles) == tolist(["cloudsqlsuperuser"])
    )
    error_message = "The logins are not the seven of #434 and #437, with the setup login alone able to make roles."
  }

  assert {
    condition = toset([for rule in google_project_iam_member.database_access : rule.role]) == toset([
      "roles/cloudsql.client",
      "roles/cloudsql.instanceUser",
    ])
    error_message = "A database login's account holds a role beyond reaching the instance and signing in."
  }

  assert {
    condition = {
      for step, job in google_cloud_run_v2_job.database_step :
      step => one([for variable in job.template[0].template[0].containers[0].env : variable.value if variable.name == "DATABASE_USER"])
      } == {
      guard   = "account@project.iam"
      migrate = "account@project.iam"
    }
    error_message = "The run's steps on the database are not guard and migrate, each told its login."
  }

  # The guard holds every login to the roles script and the migration's catalog test reads the
  # same script, so each step is told all of them.
  assert {
    condition = alltrue([
      for job in google_cloud_run_v2_job.database_step : length(setsubtract(
        ["DATABASE_ADMIN_ROLE", "DATABASE_LOGIN_SETUP", "DATABASE_LOGIN_MIGRATOR", "DATABASE_LOGIN_SERVER", "DATABASE_LOGIN_SIGNIN", "DATABASE_LOGIN_JOBS", "DATABASE_LOGIN_MASTER", "DATABASE_LOGIN_WORKER"],
        [for variable in job.template[0].template[0].containers[0].env : variable.name],
      )) == 0
    ])
    error_message = "A step on the database is not told every login and the setup's role."
  }

  assert {
    condition     = alltrue([for job in google_cloud_run_v2_job.database_step : job.template[0].template[0].max_retries == 0])
    error_message = "A failed step on the database would be run again by itself."
  }

  assert {
    condition = output.settings == join(" ", [
      "server=DATABASE_INSTANCE=${output.database},DATABASE_NAME=inferno,DATABASE_USER=account@project.iam,INFERNO_ENTERED_PROJECT=example,INFERNO_ENVIRONMENT=staging,INFERNO_IMPORTS=${google_cloud_tasks_queue.imports[0].id},INFERNO_RAW_BUCKET=example-raw",
      "signin=DATABASE_INSTANCE=${output.database},DATABASE_NAME=inferno,DATABASE_USER=account@project.iam,INFERNO_ENVIRONMENT=staging,INFERNO_RAW_BUCKET=example-raw,MAIL_KEY_SECRET=projects/example/secrets/resend-api-key",
      "master=DATABASE_INSTANCE=${output.database},DATABASE_NAME=inferno,DATABASE_USER=account@project.iam,INFERNO_ENVIRONMENT=staging,OPERATOR_ACTION_JOB=projects/example/locations/asia-northeast1/jobs/operator-action",
      "worker=DATABASE_INSTANCE=${output.database},DATABASE_NAME=inferno,DATABASE_USER=account@project.iam,INFERNO_ENVIRONMENT=staging,INFERNO_PARSER=${google_cloud_run_v2_service.parser[0].uri},INFERNO_PROJECT=example,INFERNO_RAW_BUCKET=example-raw,INFERNO_SAMPLES=example-samples",
    ])
    error_message = "The services' settings are not the database's instance, its name, each one's login and the environment's name, the shared raw bucket and the sign-in service's mail key reference."
  }
}

# The module with the switch on: the ledger's bucket (ledger.tf). Each line is a rule that a later
# change could drop without any plan complaining: in Tokyo, by IAM alone and never public; every
# object kept 365 days, the policy not locked (locking is production's switch's to decide), and
# deleted by one lifecycle rule the day after; never emptied by OpenTofu to be removed.
run "the_ledger_keeps_each_entry_a_year" {
  command = plan

  module {
    source = "../../modules/platform"
  }

  variables {
    project_id  = "example"
    environment = "staging"
    identity    = true
  }

  assert {
    condition = (
      length(google_storage_bucket.ledger) == 1
      && google_storage_bucket.ledger[0].project == "example"
      && google_storage_bucket.ledger[0].name == "example-ledger"
      && google_storage_bucket.ledger[0].location == "asia-northeast1"
      && output.ledger_bucket == "example-ledger"
    )
    error_message = "The ledger is not one bucket, the project's <project>-ledger, in Tokyo, or the module does not name it."
  }

  assert {
    condition = (
      google_storage_bucket.ledger[0].uniform_bucket_level_access
      && google_storage_bucket.ledger[0].public_access_prevention == "enforced"
    )
    error_message = "The ledger's bucket is not reached by IAM alone, or could be made public."
  }

  assert {
    condition = (
      tonumber(google_storage_bucket.ledger[0].retention_policy[0].retention_period) == 365 * 24 * 60 * 60
      && !google_storage_bucket.ledger[0].retention_policy[0].is_locked
    )
    error_message = "The ledger does not keep each object 365 days, or its retention is locked, which cannot be undone."
  }

  assert {
    condition     = !google_storage_bucket.ledger[0].force_destroy
    error_message = "OpenTofu would empty the ledger's bucket to remove it."
  }

  assert {
    condition = (
      length(google_storage_bucket.ledger[0].lifecycle_rule) == 1
      && one(google_storage_bucket.ledger[0].lifecycle_rule[0].action).type == "Delete"
      && one(google_storage_bucket.ledger[0].lifecycle_rule[0].condition).age == 366
    )
    error_message = "The ledger's bucket has not exactly one lifecycle rule, deleting an object at 366 days."
  }

  assert {
    condition = (
      one(google_storage_bucket.ledger[0].lifecycle_rule[0].condition).age * 24 * 60 * 60
      > tonumber(google_storage_bucket.ledger[0].retention_policy[0].retention_period)
    )
    error_message = "The ledger's lifecycle rule would delete an object still under retention."
  }
}

run "the_operators_log_keeps_each_entry_180_days" {
  command = plan

  module {
    source = "../../modules/platform"
  }

  variables {
    project_id  = "example"
    environment = "staging"
    identity    = true
  }

  assert {
    condition = (
      length(google_storage_bucket.operator_log) == 1
      && google_storage_bucket.operator_log[0].project == "example"
      && google_storage_bucket.operator_log[0].name == "example-operator-log"
      && google_storage_bucket.operator_log[0].location == "asia-northeast1"
      && google_storage_bucket.operator_log[0].uniform_bucket_level_access
      && google_storage_bucket.operator_log[0].public_access_prevention == "enforced"
      && !google_storage_bucket.operator_log[0].force_destroy
    )
    error_message = "The operator's log is not one bucket, the project's <project>-operator-log, in Tokyo, reached by IAM alone and never emptied by OpenTofu."
  }

  assert {
    condition = (
      tonumber(google_storage_bucket.operator_log[0].retention_policy[0].retention_period) == 180 * 24 * 60 * 60
      && !google_storage_bucket.operator_log[0].retention_policy[0].is_locked
      && length(google_storage_bucket.operator_log[0].lifecycle_rule) == 1
      && one(google_storage_bucket.operator_log[0].lifecycle_rule[0].action).type == "Delete"
      && one(google_storage_bucket.operator_log[0].lifecycle_rule[0].condition).age == 181
    )
    error_message = "The operator's log does not keep each entry 180 days and delete it the day after, or its retention is locked, which cannot be undone."
  }

  assert {
    condition = (
      length(google_storage_bucket_iam_member.sign_in_writes_operator_log) == 1
      && google_storage_bucket_iam_member.sign_in_writes_operator_log[0].role == "roles/storage.objectCreator"
      && google_storage_bucket_iam_member.sign_in_writes_operator_log[0].member == "serviceAccount:${google_service_account.sign_in[0].email}"
    )
    error_message = "The sign-in service's account is not given the operator's log to create objects in, and that alone."
  }
}

run "the_raw_store_is_private_and_write_once" {
  command = plan

  module {
    source = "../../modules/platform"
  }

  variables {
    project_id  = "example"
    environment = "staging"
    identity    = true
  }

  override_resource {
    target = google_service_account.server
    values = {
      email  = "server@example.iam.gserviceaccount.com"
      member = "serviceAccount:server@example.iam.gserviceaccount.com"
    }
  }

  override_resource {
    target = google_project_iam_custom_role.raw_upload[0]
    values = {
      id = "projects/example/roles/rawUpload"
    }
  }

  override_resource {
    target = google_service_account.jobrunner[0]
    values = {
      email = "jobrunner@example.iam.gserviceaccount.com"
    }
  }

  override_resource {
    target = google_project_iam_custom_role.raw_cleanup[0]
    values = {
      id = "projects/example/roles/rawCleanup"
    }
  }

  assert {
    condition = (
      length(google_storage_bucket.raw) == 1
      && google_storage_bucket.raw[0].project == "example"
      && google_storage_bucket.raw[0].name == "example-raw"
      && google_storage_bucket.raw[0].location == "asia-northeast1"
      && google_storage_bucket.raw[0].uniform_bucket_level_access
      && google_storage_bucket.raw[0].public_access_prevention == "enforced"
      && !google_storage_bucket.raw[0].force_destroy
      && tonumber(one(google_storage_bucket.raw[0].soft_delete_policy).retention_duration_seconds) == 14 * 24 * 60 * 60
    )
    error_message = "Raw uploads need a private Tokyo bucket and 14-day soft delete."
  }

  assert {
    condition = (
      length(google_storage_bucket.raw[0].lifecycle_rule) == 1
      && one(google_storage_bucket.raw[0].lifecycle_rule[0].action).type == "Delete"
      && one(google_storage_bucket.raw[0].lifecycle_rule[0].condition).age == 2
      && toset(one(google_storage_bucket.raw[0].lifecycle_rule[0].condition).matches_prefix) == toset(["incoming/"])
    )
    error_message = "Only incoming objects may be deleted automatically and only after the active reservation window."
  }

  assert {
    condition = (
      length(google_storage_bucket.raw[0].cors) == 1
      && toset(one(google_storage_bucket.raw[0].cors).origin) == toset(["https://staging.inferno.racing"])
      && toset(one(google_storage_bucket.raw[0].cors).method) == toset(["PUT"])
      && toset(one(google_storage_bucket.raw[0].cors).response_header) == toset(["Content-Type", "Content-Range", "Range"])
      && one(google_storage_bucket.raw[0].cors).max_age_seconds == 3600
    )
    error_message = "The bucket CORS configuration must cover the staging site's PUT, including progress via the Range header."
  }

  assert {
    condition = (
      length(google_project_iam_custom_role.raw_upload) == 1
      && google_project_iam_custom_role.raw_upload[0].project == "example"
      && google_project_iam_custom_role.raw_upload[0].role_id == "rawUpload"
      && toset(google_project_iam_custom_role.raw_upload[0].permissions) == toset(["storage.objects.create", "storage.objects.get"])
      && length(google_storage_bucket_iam_member.server_uploads_raw) == 1
      && google_storage_bucket_iam_member.server_uploads_raw[0].bucket == "example-raw"
      && google_storage_bucket_iam_member.server_uploads_raw[0].role == "projects/example/roles/rawUpload"
      && google_storage_bucket_iam_member.server_uploads_raw[0].member == "serviceAccount:server@example.iam.gserviceaccount.com"
    )
    error_message = "Only the staging server must have the exact bucket-scoped create and get permissions."
  }

  assert {
    condition = (
      length(google_project_iam_custom_role.raw_cleanup) == 1
      && google_project_iam_custom_role.raw_cleanup[0].project == "example"
      && google_project_iam_custom_role.raw_cleanup[0].role_id == "rawCleanup"
      && toset(google_project_iam_custom_role.raw_cleanup[0].permissions) == toset(["storage.objects.list", "storage.objects.delete"])
      && length(google_storage_bucket_iam_member.jobrunner_cleans_raw) == 1
      && google_storage_bucket_iam_member.jobrunner_cleans_raw[0].bucket == "example-raw"
      && google_storage_bucket_iam_member.jobrunner_cleans_raw[0].role == "projects/example/roles/rawCleanup"
      && google_storage_bucket_iam_member.jobrunner_cleans_raw[0].member == "serviceAccount:jobrunner@example.iam.gserviceaccount.com"
    )
    error_message = "Only the hourly job may have the raw cleanup role, scoped to the raw bucket."
  }

  assert {
    condition     = length(google_storage_bucket.raw[0].logging) == 0
    error_message = "The raw store must not require an external access log writer before the organization policy is resolved."
  }
}

run "an_import_gives_each_account_its_part_alone" {
  command = plan

  module {
    source = "../../modules/platform"
  }

  variables {
    project_id  = "example"
    environment = "staging"
    identity    = true
  }

  override_resource {
    target = google_service_account.parser[0]
    values = { email = "parser@example.iam.gserviceaccount.com" }
  }

  override_resource {
    target = google_service_account.worker[0]
    values = { email = "worker@example.iam.gserviceaccount.com" }
  }

  override_resource {
    target = google_service_account.importer[0]
    values = { email = "importer@example.iam.gserviceaccount.com" }
  }

  override_resource {
    target = google_service_account.jobrunner[0]
    values = { email = "jobrunner@example.iam.gserviceaccount.com" }
  }

  override_resource {
    target = google_service_account.server
    values = { email = "server@example.iam.gserviceaccount.com" }
  }

  override_resource {
    target = google_cloud_run_v2_service.worker[0]
    values = { uri = "https://worker.example" }
  }

  assert {
    condition = alltrue([
      for service in [google_cloud_run_v2_service.parser[0], google_cloud_run_v2_service.worker[0]] : !service.invoker_iam_disabled
    ])
    error_message = "The parser or the worker would answer anyone."
  }

  assert {
    condition = (
      google_cloud_run_v2_service.parser[0].template[0].service_account == "parser@example.iam.gserviceaccount.com"
      && google_cloud_run_v2_service.parser[0].template[0].max_instance_request_concurrency == 1
      && google_cloud_run_v2_service.worker[0].template[0].service_account == "worker@example.iam.gserviceaccount.com"
      && google_cloud_run_v2_service.worker[0].template[0].scaling[0].max_instance_count == 1
    )
    error_message = "The parser does not take one file at a time as itself, or the worker is not one instance as itself."
  }

  assert {
    condition = (
      google_cloud_run_v2_service_iam_member.worker_calls_parser[0].member == "serviceAccount:worker@example.iam.gserviceaccount.com"
      && google_cloud_run_v2_service_iam_member.worker_calls_parser[0].name == "parser"
      && google_cloud_run_v2_service_iam_member.importer_calls_worker[0].member == "serviceAccount:importer@example.iam.gserviceaccount.com"
      && google_cloud_run_v2_service_iam_member.importer_calls_worker[0].name == "worker"
    )
    error_message = "Another than the worker calls the parser, or another than the queue calls the worker."
  }

  assert {
    condition = (
      { for of, rule in google_cloud_tasks_queue_iam_member.adds_imports : of => "${rule.role} ${rule.member}" } == {
        jobs   = "roles/cloudtasks.enqueuer serviceAccount:jobrunner@example.iam.gserviceaccount.com"
        server = "roles/cloudtasks.enqueuer serviceAccount:server@example.iam.gserviceaccount.com"
      }
      && { for of, rule in google_service_account_iam_member.acts_as_importer : of => "${rule.role} ${rule.member} ${rule.service_account_id}" } == {
        jobs   = "roles/iam.serviceAccountUser serviceAccount:jobrunner@example.iam.gserviceaccount.com projects/example/serviceAccounts/importer@example.iam.gserviceaccount.com"
        server = "roles/iam.serviceAccountUser serviceAccount:server@example.iam.gserviceaccount.com projects/example/serviceAccounts/importer@example.iam.gserviceaccount.com"
      }
      && google_cloud_tasks_queue.imports[0].http_target[0].uri_override[0].uri_override_enforce_mode == "ALWAYS"
      && google_cloud_tasks_queue.imports[0].http_target[0].uri_override[0].host == "worker.example"
      && google_cloud_tasks_queue.imports[0].http_target[0].oidc_token[0].service_account_email == "importer@example.iam.gserviceaccount.com"
    )
    error_message = "Another than the server and the hourly job adds imports, or a task says for itself where it goes or as whom."
  }

  assert {
    condition = (
      google_storage_bucket_iam_member.worker_reads_raw[0].role == "roles/storage.legacyObjectReader"
      && toset(keys(google_storage_bucket_iam_member.worker_keeps_samples)) == toset(["roles/storage.objectCreator", "roles/storage.objectViewer"])
      && google_storage_bucket_iam_member.worker_removes_samples[0].bucket == "example-samples"
      && google_storage_bucket_iam_member.worker_removes_samples[0].role == google_project_iam_custom_role.raw_cleanup[0].id
      && google_project_iam_member.worker_queries[0].role == "roles/bigquery.user"
      && google_service_account_iam_member.worker_signs_as_itself[0].member == "serviceAccount:worker@example.iam.gserviceaccount.com"
    )
    error_message = "The worker could list or change originals, replace samples, read datasets it did not make, or not sign its links."
  }

  assert {
    condition = (
      toset(google_project_iam_custom_role.entered_append[0].permissions) == toset(["bigquery.tables.get", "bigquery.tables.updateData"])
      && toset(google_project_iam_custom_role.entered_dataset_lookup[0].permissions) == toset(["bigquery.datasets.get"])
      && google_project_iam_member.server_streams[0].member == "serviceAccount:server@example.iam.gserviceaccount.com"
      && google_project_iam_member.server_streams[0].condition[0].expression == "resource.type == 'bigquery.googleapis.com/Table' && resource.name.startsWith('projects/example/datasets/team_') && resource.name.endsWith('/tables/entered_rows')"
      && toset(google_project_iam_custom_role.entered_window_input[0].permissions) == toset(["bigquery.tables.getData"])
      && google_project_iam_member.jobs_read_window_inputs[0].member == "serviceAccount:jobrunner@example.iam.gserviceaccount.com"
    )
    error_message = "Check the server's metadata and append rights and the job's read access to the stint window inputs."
  }

  assert {
    condition = (
      google_project_iam_member.server_queries[0].member == "serviceAccount:server@example.iam.gserviceaccount.com"
      && toset(google_project_iam_custom_role.telemetry_job[0].permissions) == toset(["bigquery.jobs.create"])
      && toset(google_project_iam_custom_role.telemetry_read[0].permissions) == toset(["bigquery.tables.get", "bigquery.tables.getData"])
      && google_project_iam_member.server_telemetry[0].condition[0].expression == "resource.type == 'bigquery.googleapis.com/Table' && resource.name.startsWith('projects/example/datasets/team_') && resource.name.extract('/tables/{table}') in ['structure', 'recording_file', 'structure_v2_file', 'sample_file']"
      && google_storage_bucket_iam_member.server_reads_parquet[0].role == "roles/storage.objectViewer"
      && google_storage_bucket_iam_member.server_reads_parquet[0].bucket == "example-samples"
    )
    error_message = "Restrict the telemetry reader to query creation, the structure and measurement inputs, and derived Parquet."
  }

  assert {
    condition = (
      google_storage_bucket.selections[0].name == "example-selections"
      && google_storage_bucket.selections[0].uniform_bucket_level_access
      && google_storage_bucket.selections[0].public_access_prevention == "enforced"
      && one(google_storage_bucket.selections[0].soft_delete_policy).retention_duration_seconds == 0
      && one(one(google_storage_bucket.selections[0].lifecycle_rule).condition).age == 1
      && one(one(google_storage_bucket.selections[0].lifecycle_rule).action).type == "Delete"
      && toset(google_project_iam_custom_role.selection["selectionSource"].permissions) == toset(["bigquery.tables.export"])
      && google_project_iam_member.server_exports_samples[0].condition[0].expression == "resource.type == 'bigquery.googleapis.com/Table' && resource.name.startsWith('projects/example/datasets/team_') && resource.name.endsWith('/tables/sample_file')"
      && google_storage_bucket_iam_member.server_exports[0].bucket == "example-selections"
      && toset(google_project_iam_custom_role.selection["selectionExport"].permissions) == toset(["storage.objects.create", "storage.objects.delete", "storage.objects.list"])
      && google_service_account.parquet_reader[0].account_id == "parquet-reader"
      && google_service_account_iam_member.server_signs_parquet[0].member == "serviceAccount:${google_service_account.server.email}"
      && toset(google_project_iam_custom_role.selection["parquetSign"].permissions) == toset(["iam.serviceAccounts.signBlob"])
      && toset(google_project_iam_custom_role.selection["parquetGet"].permissions) == toset(["storage.objects.get"])
      && google_storage_bucket_iam_member.signer["published_samples_only"].bucket == "example-samples"
      && google_storage_bucket_iam_member.signer["published_samples_only"].condition[0].expression == "resource.name.startsWith('projects/_/buckets/example-samples/objects/t/') && resource.name.endsWith('/samples.parquet')"
      && google_storage_bucket_iam_member.signer["selection_shards_only"].bucket == "example-selections"
      && google_storage_bucket_iam_member.signer["selection_shards_only"].condition[0].expression == "resource.name.startsWith('projects/_/buckets/example-selections/objects/t/') && resource.name.endsWith('.parquet')"
    )
    error_message = "Only the private, disposable selection bucket accepts exports. A separate signer can only fetch named Parquet objects."
  }

  assert {
    condition = (
      google_storage_bucket.samples[0].name == "example-samples"
      && google_storage_bucket.samples[0].uniform_bucket_level_access
      && google_storage_bucket.samples[0].public_access_prevention == "enforced"
      && length(google_storage_bucket.samples[0].lifecycle_rule) == 1
      && one(google_storage_bucket.samples[0].lifecycle_rule[0].condition).age == 1
      && one(google_storage_bucket.samples[0].lifecycle_rule[0].condition).matches_suffix == tolist([".unchecked"])
    )
    error_message = "The samples' bucket is not private, or it drops more than what was stored to be checked."
  }
}

run "an_unknown_environment_is_refused" {
  command = plan

  module {
    source = "../../modules/platform"
  }

  variables {
    project_id  = "example"
    environment = "stagin"
    identity    = true
  }

  expect_failures = [var.environment]
}

# A Debug build knows a third name, local, for a run at a desk (#434, slice 4), which serves the
# sign-in pages itself and reaches a database with no password. The image is published in Release
# and stops at start when told it; a plan refuses it before that.
run "the_desks_environment_is_refused" {
  command = plan

  module {
    source = "../../modules/platform"
  }

  variables {
    project_id  = "example"
    environment = "local"
    identity    = true
  }

  expect_failures = [var.environment]
}

# The module with the switch on: the master tool (master.tf), behind IAP on its own run.app address.
# Each line is a rule that a later change could drop without any plan complaining: IAP on and the
# invoker check on, so that only IAP's agent reaches the service; one instance at most; an account
# of its own with a database login's two roles and no other, told the database, its login and the
# environment; IAP's agent the only invoker; the pipeline's two grants, for its check,
# and no person's grant, which the owner makes by hand (infra/bootstrap/master_access.sh).
run "the_master_tool_is_behind_iap" {
  command = plan

  module {
    source = "../../modules/platform"
  }

  variables {
    project_id  = "example"
    environment = "staging"
    identity    = true
  }

  override_resource {
    target = google_service_account.master
    values = {
      email  = "master@example.iam.gserviceaccount.com"
      member = "serviceAccount:master@example.iam.gserviceaccount.com"
    }
  }

  override_resource {
    target = google_project_service_identity.iap
    values = {
      email  = "service-123456789012@gcp-sa-iap.iam.gserviceaccount.com"
      member = "serviceAccount:service-123456789012@gcp-sa-iap.iam.gserviceaccount.com"
    }
  }

  override_data {
    target = data.google_project.master
    values = {
      number = "123456789012"
    }
  }

  assert {
    condition = (
      length(google_cloud_run_v2_service.master) == 1
      && google_cloud_run_v2_service.master[0].name == "master"
      && google_cloud_run_v2_service.master[0].location == "asia-northeast1"
      && google_cloud_run_v2_service.master[0].template[0].service_account == "master@example.iam.gserviceaccount.com"
    )
    error_message = "The master tool is not one service, \"master\", in Tokyo, under its own account."
  }

  assert {
    condition = (
      google_cloud_run_v2_service.master[0].iap_enabled
      && !google_cloud_run_v2_service.master[0].invoker_iam_disabled
      && google_cloud_run_v2_service.master[0].ingress == "INGRESS_TRAFFIC_ALL"
    )
    error_message = "The master tool is not behind IAP with Cloud Run's invoker check on as well."
  }

  assert {
    condition = (
      google_cloud_run_v2_service.master[0].template[0].scaling[0].max_instance_count == 1
      && google_cloud_run_v2_service.master[0].template[0].scaling[0].min_instance_count == 0
    )
    error_message = "The master tool is not one instance at most, scaled to zero."
  }

  assert {
    condition     = google_cloud_run_v2_service.master[0].template[0].containers[0].image == "us-docker.pkg.dev/cloudrun/container/hello"
    error_message = "Before a run gives it its image, the master tool would run something other than Google's sample."
  }

  assert {
    condition = (
      google_project_service.iap[0].service == "iap.googleapis.com"
      && !google_project_service.iap[0].disable_on_destroy
    )
    error_message = "IAP's API is not turned on with the master tool, or would be turned off with it."
  }

  assert {
    condition = (
      length(google_cloud_run_v2_service_iam_member.iap_invokes_master) == 1
      && google_cloud_run_v2_service_iam_member.iap_invokes_master[0].name == "master"
      && google_cloud_run_v2_service_iam_member.iap_invokes_master[0].role == "roles/run.invoker"
      && google_cloud_run_v2_service_iam_member.iap_invokes_master[0].member == "serviceAccount:service-123456789012@gcp-sa-iap.iam.gserviceaccount.com"
    )
    error_message = "IAP's agent alone is not the master tool's invoker."
  }

  assert {
    condition = (
      length(google_iap_web_cloud_run_service_iam_member.pipeline_through_iap) == 1
      && google_iap_web_cloud_run_service_iam_member.pipeline_through_iap[0].project == "123456789012"
      && google_iap_web_cloud_run_service_iam_member.pipeline_through_iap[0].location == "asia-northeast1"
      && google_iap_web_cloud_run_service_iam_member.pipeline_through_iap[0].cloud_run_service_name == "master"
      && google_iap_web_cloud_run_service_iam_member.pipeline_through_iap[0].role == "roles/iap.httpsResourceAccessor"
      && google_iap_web_cloud_run_service_iam_member.pipeline_through_iap[0].member == "serviceAccount:pipeline@example.iam.gserviceaccount.com"
    )
    error_message = "The pipeline is not granted passage through IAP to the master tool alone, under the project's number."
  }

  assert {
    condition = (
      length(google_service_account_iam_member.pipeline_signs_as_itself) == 1
      && google_service_account_iam_member.pipeline_signs_as_itself[0].service_account_id == "projects/example/serviceAccounts/pipeline@example.iam.gserviceaccount.com"
      && google_service_account_iam_member.pipeline_signs_as_itself[0].role == "roles/iam.serviceAccountTokenCreator"
      && google_service_account_iam_member.pipeline_signs_as_itself[0].member == "serviceAccount:pipeline@example.iam.gserviceaccount.com"
    )
    error_message = "The pipeline may not sign as itself, or may sign as another account."
  }

  assert {
    condition = toset([
      for grant in google_project_iam_member.database_access : grant.role if grant.member == "serviceAccount:master@example.iam.gserviceaccount.com"
    ]) == toset(["roles/cloudsql.client", "roles/cloudsql.instanceUser"])
    error_message = "The master tool's account does not hold exactly a database login's two roles."
  }

  assert {
    condition = local.service_settings["master"] == {
      DATABASE_INSTANCE   = google_sql_database_instance.main[0].connection_name
      DATABASE_NAME       = "inferno"
      DATABASE_USER       = "master@example.iam"
      INFERNO_ENVIRONMENT = "staging"
      OPERATOR_ACTION_JOB = "projects/example/locations/asia-northeast1/jobs/operator-action"
    }
    error_message = "The master tool is not told the database, its own login, the environment and the job it starts, and nothing else."
  }

  assert {
    condition = (
      length(google_cloud_run_v2_job_iam_member.master_starts_operator_action) == 1
      && google_cloud_run_v2_job_iam_member.master_starts_operator_action[0].name == "operator-action"
      && google_cloud_run_v2_job_iam_member.master_starts_operator_action[0].location == "asia-northeast1"
      && google_cloud_run_v2_job_iam_member.master_starts_operator_action[0].role == "roles/run.invoker"
      && google_cloud_run_v2_job_iam_member.master_starts_operator_action[0].member == "serviceAccount:master@example.iam.gserviceaccount.com"
      && length([for rule in google_project_iam_member.database_access : rule if strcontains(rule.member, "master@") && startswith(rule.role, "roles/run.")]) == 0
    )
    error_message = "The master tool's account may not start operator-action alone, or holds another Cloud Run right."
  }
}
