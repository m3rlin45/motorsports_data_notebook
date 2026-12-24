# Production's Phase B plan (#434), tested with mock providers. The module tests
# also cover both off configurations, with and without the pre-provisioned mail slot.

mock_provider "google" {
  mock_resource "google_sql_database_instance" {
    defaults = {
      connection_name = "inferno-racing-prod:asia-northeast1:main"
    }
  }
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

run "production_has_identity" {
  command = plan

  assert {
    condition     = output.services == "server signin master"
    error_message = "Production must deploy the web server, sign-in service and master tool."
  }

  assert {
    condition     = output.sites == "server=inferno-racing-prod signin=inferno-racing-prod-auth"
    error_message = "Production must deploy the main and sign-in Hosting sites."
  }

  assert {
    condition     = join(" ", module.platform.sign_in_domains) == "auth.inferno.racing"
    error_message = "Production's sign-in site must use auth.inferno.racing."
  }

  assert {
    condition     = output.database == "inferno-racing-prod:asia-northeast1:main"
    error_message = "Production's pipeline must receive the database connection name."
  }

  assert {
    condition = (
      [for entry in split(" ", output.settings) : split("=", entry)[0]] == ["server", "signin", "master"]
      && alltrue([
        for entry in split(" ", output.settings) :
        strcontains("${entry},", "INFERNO_ENVIRONMENT=production,")
        && strcontains("${entry},", "DATABASE_INSTANCE=${output.database},")
      ])
    )
    error_message = "Each production service must receive its environment and database connection name."
  }

  assert {
    condition     = output.commands == "break-glass make-team operator-action prove-mail support-person"
    error_message = "Production's pipeline must configure the operator's command jobs."
  }

  assert {
    condition     = output.scheduled == "jobs security-ledger"
    error_message = "Production's pipeline must configure the scheduled job runner."
  }

  assert {
    condition     = module.platform.raw_bucket == "" && !strcontains(output.settings, "INFERNO_RAW_BUCKET=")
    error_message = "Production must have no raw upload bucket or upload setting yet."
  }

  assert {
    condition     = output.iap == "master"
    error_message = "Production's pipeline must check the master tool through IAP."
  }

  assert {
    condition = (
      module.platform.mail_key_secret == "projects/inferno-racing-prod/secrets/resend-api-key"
      && [for entry in split(" ", output.settings) : split("=", entry)[0] if strcontains(entry, "MAIL_KEY_SECRET=")] == ["signin"]
      && strcontains("${split(" ", output.settings)[1]},", "MAIL_KEY_SECRET=${module.platform.mail_key_secret},")
    )
    error_message = "Only production's sign-in service must receive the reference to its existing mail secret."
  }
}

# The module with production's switch on, with the slot asked for or not: the sign-in
# service is planned with the key's slot, its one grant and the reference to it, the same either
# way, so that turning the switch on can never plan a service that cannot start, nor a second
# slot. (The sign-in service's precondition refuses a plan with one but not the other.)
run "the_switch_brings_the_slot_and_its_reference" {
  command = plan

  module {
    source = "../../modules/platform"
  }

  variables {
    project_id      = "inferno-racing-prod"
    environment     = "production"
    identity        = true
    mail_key        = false
    sign_in_domains = [{ name = "auth.example.test" }]
  }

  assert {
    condition = (
      length(google_cloud_run_v2_service.sign_in) == 1
      && length(google_project_service.mail_key) == 1
      && length(google_secret_manager_secret.mail_key) == 1
      && length(google_secret_manager_secret_iam_member.sign_in_reads_mail_key) == 1
      && output.mail_key_secret == "projects/inferno-racing-prod/secrets/resend-api-key"
      && local.program_settings["signin"]["MAIL_KEY_SECRET"] == output.mail_key_secret
      && !contains(keys(local.program_settings["server"]), "MAIL_KEY_SECRET")
    )
    error_message = "With the switch on, the sign-in service is not planned with exactly the key's slot, its grant and the reference to it."
  }
}

run "the_switch_and_the_slot_asked_for_make_one_slot" {
  command = plan

  module {
    source = "../../modules/platform"
  }

  variables {
    project_id      = "inferno-racing-prod"
    environment     = "production"
    identity        = true
    mail_key        = true
    sign_in_domains = [{ name = "auth.example.test" }]
  }

  assert {
    condition = (
      length(google_project_service.mail_key) == 1
      && length(google_secret_manager_secret.mail_key) == 1
      && length(google_secret_manager_secret_iam_member.sign_in_reads_mail_key) == 1
      && local.program_settings["signin"]["MAIL_KEY_SECRET"] == output.mail_key_secret
      && output.mail_key_secret == "projects/inferno-racing-prod/secrets/resend-api-key"
    )
    error_message = "With the switch on and the slot asked for besides, there is not exactly one slot, one grant and the one reference."
  }

  assert {
    condition = (
      length(google_storage_bucket.raw) == 0
      && length(google_project_iam_custom_role.raw_upload) == 0
      && length(google_storage_bucket_iam_member.server_uploads_raw) == 0
      && length(google_project_iam_custom_role.raw_cleanup) == 0
      && length(google_storage_bucket_iam_member.jobrunner_cleans_raw) == 0
      && !strcontains(output.settings, "INFERNO_RAW_BUCKET=")
    )
    error_message = "Production must have no raw upload storage resources, IAM grants or startup setting yet."
  }
}

run "off_means_absent" {
  command = plan

  module {
    source = "../../modules/platform"
  }

  variables {
    project_id      = "example"
    environment     = "production"
    identity        = false
    mail_key        = false
    sign_in_domains = [{ name = "auth.example.test" }]
  }

  assert {
    condition = (
      length(google_service_account.sign_in) == 0
      && length(google_cloud_run_v2_service.sign_in) == 0
      && length(google_firebase_hosting_site.sign_in) == 0
      && length(google_firebase_hosting_custom_domain.sign_in) == 0
    )
    error_message = "With the switch off, something of the sign-in host is still in the plan."
  }

  assert {
    condition = (
      length(google_project_service.database) == 0
      && length(google_sql_database_instance.main) == 0
      && length(google_sql_database.main) == 0
      && length(google_sql_user.login) == 0
      && length(google_service_account.setup) == 0
      && length(google_service_account.migrator) == 0
      && length(google_project_iam_member.database_access) == 0
      && length(google_cloud_run_v2_job.database_step) == 0
    )
    error_message = "With the switch off, something of the database is still in the plan."
  }

  assert {
    condition     = length(google_cloud_run_v2_job.command) == 0
    error_message = "With the switch off, an operator's command is still in the plan."
  }

  assert {
    condition     = length(google_storage_bucket.ledger) == 0 && output.ledger_bucket == ""
    error_message = "With the switch off, the ledger's bucket is still in the plan."
  }

  assert {
    condition = (
      length(google_project_service.scheduler) == 0
      && length(google_project_service_identity.scheduler) == 0
      && length(time_sleep.scheduler_identity_settles) == 0
      && length(google_service_account.jobrunner) == 0
      && length(google_service_account.jobs_scheduler) == 0
      && length(google_cloud_run_v2_job.jobs) == 0
      && length(google_cloud_run_v2_job_iam_member.scheduler_starts_jobs) == 0
      && length(google_cloud_scheduler_job.jobs_hourly) == 0
      && length(google_monitoring_alert_policy.jobs_failed) == 0
      && length(google_monitoring_alert_policy.jobs_absent) == 0
    )
    error_message = "With the switch off, something of the job runner is in the plan."
  }

  assert {
    condition     = length(google_storage_bucket.operator_log) == 0 && length(google_storage_bucket_iam_member.sign_in_writes_operator_log) == 0
    error_message = "With the switch off, the operator's log is still in the plan."
  }

  assert {
    condition = (
      length(google_project_service.iap) == 0
      && length(google_project_service_identity.iap) == 0
      && length(time_sleep.iap_identity_settles) == 0
      && length(data.google_project.master) == 0
      && length(google_service_account.master) == 0
      && length(google_cloud_run_v2_service.master) == 0
      && length(google_cloud_run_v2_job_iam_member.master_starts_operator_action) == 0
      && length(google_cloud_run_v2_service_iam_member.iap_invokes_master) == 0
      && length(google_iap_web_cloud_run_service_iam_member.pipeline_through_iap) == 0
      && length(google_service_account_iam_member.pipeline_signs_as_itself) == 0
      && output.iap == ""
    )
    error_message = "With the switch off, something of the master tool is in the plan."
  }

  assert {
    condition = (
      length(google_project_service.mail_key) == 0
      && length(google_secret_manager_secret.mail_key) == 0
      && length(google_secret_manager_secret_iam_member.sign_in_reads_mail_key) == 0
      && length(local.mail_settings) == 0
    )
    error_message = "With the switch off, something of mail is still in the plan."
  }

  assert {
    condition     = output.settings == ""
    error_message = "With the switch off, a service is told of a database or of its environment."
  }

  assert {
    condition     = strcontains(google_workflows_workflow.hosting_off.source_contents, "sites: [\"example\"]")
    error_message = "The off switch does not name exactly the one site."
  }
}

# The module with the switch off, the mail key's slot asked for, and a sign-in name
# given besides. The slot is two things, Secret Manager's API and the
# secret's container with no version (infra/bootstrap/mail_key_test.sh holds every file to that),
# and nothing else of #434 comes with it: no grant on the secret to any service's account, no
# program told where it is, no job that can prove it, and every other absence of the switch's
# holds as it does above. (The project's Owner can read any secret: no grant here gives that.)
run "the_mail_keys_slot_alone" {
  command = plan

  module {
    source = "../../modules/platform"
  }

  variables {
    project_id      = "inferno-racing-prod"
    environment     = "production"
    identity        = false
    mail_key        = true
    sign_in_domains = [{ name = "auth.example.test" }]
  }

  assert {
    condition = (
      length(google_project_service.mail_key) == 1
      && google_project_service.mail_key[0].project == "inferno-racing-prod"
      && google_project_service.mail_key[0].service == "secretmanager.googleapis.com"
      && !google_project_service.mail_key[0].disable_on_destroy
    )
    error_message = "Secret Manager's API is not turned on for the slot, or would be turned off with it."
  }

  assert {
    condition = (
      length(google_secret_manager_secret.mail_key) == 1
      && google_secret_manager_secret.mail_key[0].project == "inferno-racing-prod"
      && google_secret_manager_secret.mail_key[0].secret_id == "resend-api-key"
      && length(google_secret_manager_secret.mail_key[0].replication[0].auto) == 1
      && google_secret_manager_secret.mail_key[0].deletion_protection
    )
    error_message = "The slot is not production's resend-api-key, replicated by Google and kept from deletion."
  }

  assert {
    condition = (
      length(google_secret_manager_secret_iam_member.sign_in_reads_mail_key) == 0
      && length(local.mail_settings) == 0
    )
    error_message = "With the switch off, a service's account is granted the mail key, or a program is told where it is."
  }

  assert {
    condition = (
      length(google_service_account.sign_in) == 0
      && length(google_cloud_run_v2_service.sign_in) == 0
      && length(google_firebase_hosting_site.sign_in) == 0
      && length(google_firebase_hosting_custom_domain.sign_in) == 0
    )
    error_message = "With the slot asked for, something of the sign-in host is in the plan."
  }

  assert {
    condition = (
      length(google_project_service.database) == 0
      && length(google_sql_database_instance.main) == 0
      && length(google_sql_database.main) == 0
      && length(google_sql_user.login) == 0
      && length(google_service_account.setup) == 0
      && length(google_service_account.migrator) == 0
      && length(google_project_iam_member.database_access) == 0
      && length(google_cloud_run_v2_job.database_step) == 0
    )
    error_message = "With the slot asked for, something of the database is in the plan."
  }

  assert {
    condition     = length(google_cloud_run_v2_job.command) == 0
    error_message = "With the slot asked for, an operator's command (prove-mail among them) is in the plan."
  }

  assert {
    condition     = length(google_storage_bucket.ledger) == 0
    error_message = "With the slot asked for, the ledger's bucket is in the plan."
  }

  assert {
    condition = (
      length(google_project_service.scheduler) == 0
      && length(google_project_service_identity.scheduler) == 0
      && length(time_sleep.scheduler_identity_settles) == 0
      && length(google_service_account.jobrunner) == 0
      && length(google_service_account.jobs_scheduler) == 0
      && length(google_cloud_run_v2_job.jobs) == 0
      && length(google_cloud_run_v2_job_iam_member.scheduler_starts_jobs) == 0
      && length(google_cloud_scheduler_job.jobs_hourly) == 0
      && length(google_monitoring_alert_policy.jobs_failed) == 0
      && length(google_monitoring_alert_policy.jobs_absent) == 0
    )
    error_message = "With the slot asked for, something of the job runner is in the plan."
  }

  assert {
    condition     = length(google_storage_bucket.operator_log) == 0
    error_message = "With the slot asked for, the operator's log is in the plan."
  }

  assert {
    condition = (
      output.services == "server"
      && output.sites == "server=inferno-racing-prod"
      && output.database == ""
      && output.settings == ""
      && output.commands == ""
      && output.scheduled == ""
      && output.iap == ""
      && length(google_cloud_run_v2_service.master) == 0
    )
    error_message = "With the slot asked for, the run would deploy, release, find or tell more than with the switch off."
  }

  assert {
    condition     = strcontains(google_workflows_workflow.hosting_off.source_contents, "sites: [\"inferno-racing-prod\"]")
    error_message = "The off switch does not name exactly the one site."
  }
}

run "production_vault_cutover_names_both_independent_buckets" {
  command = plan

  variables {
    recovery_vault_enabled = true
  }

  assert {
    condition = (
      strcontains(output.settings, "INFERNO_SECURITY_LEDGER=inferno-racing-prod-ledger")
      && strcontains(output.settings, "INFERNO_VAULT_LEDGER=inferno-racing-vault-ledger")
      && strcontains(output.settings, "INFERNO_VAULT_OPERATOR_LOG=inferno-racing-vault-operator-log")
      && [for entry in split(" ", output.settings) : split("=", entry)[0] if strcontains(entry, "INFERNO_VAULT_LEDGER=")] == ["signin"]
    )
    error_message = "Enabling the independently provisioned vault must configure both buckets for the sign-in service alone."
  }
}

run "the_security_ledger_failure_and_absence_alerts_are_separate" {
  command = plan

  module {
    source = "../../modules/platform"
  }

  variables {
    project_id  = "example"
    environment = "production"
    identity    = true
  }

  assert {
    condition = (
      length(google_monitoring_alert_policy.ledger_failed) == 1
      && google_monitoring_alert_policy.ledger_failed[0].user_labels["mails"] == "owner"
      && strcontains(google_monitoring_alert_policy.ledger_failed[0].conditions[0].condition_threshold[0].filter, "resource.labels.job_name = \"security-ledger\"")
      && strcontains(google_monitoring_alert_policy.ledger_failed[0].conditions[0].condition_threshold[0].filter, "metric.labels.result = \"failed\"")
      && google_monitoring_alert_policy.ledger_failed[0].conditions[0].condition_threshold[0].threshold_value == 0
      && length(google_monitoring_alert_policy.ledger_absent) == 1
      && google_monitoring_alert_policy.ledger_absent[0].user_labels["mails"] == "owner"
      && strcontains(google_monitoring_alert_policy.ledger_absent[0].conditions[0].condition_absent[0].filter, "resource.labels.job_name = \"security-ledger\"")
      && google_monitoring_alert_policy.ledger_absent[0].conditions[0].condition_absent[0].duration == "12600s"
    )
    error_message = "Production must have separate owner alerts on failed and absent security ledger drains."
  }
}
