# Production's switch (#433, ruling 57; #434 B10), checked without Google Cloud: the providers are
# stand-ins, so a plan is made from the configuration alone. `tofu test`, in this folder.
#
# Production runs staging's image at every release. What it must not get before the owner's word
# is anything #434 adds to an environment: this fails the day production's plan holds any of it.

mock_provider "google" {
  mock_resource "google_service_account" {
    defaults = {
      email  = "account@project.iam.gserviceaccount.com"
      member = "serviceAccount:account@project.iam.gserviceaccount.com"
    }
  }
}
mock_provider "google-beta" {}
mock_provider "time" {}

# Production as it is declared (main.tf). The two outputs are what the run's steps read, and each
# is made from the resources themselves.
run "production_is_held_back" {
  command = plan

  assert {
    condition     = output.services == "server"
    error_message = "Production's run would deploy more than the web server."
  }

  assert {
    condition     = output.sites == "server=inferno-racing-prod"
    error_message = "Production's run would release more than the main site."
  }

  assert {
    condition     = output.database == ""
    error_message = "Production's run would find a database."
  }

  assert {
    condition     = output.settings == ""
    error_message = "Production's services would be told of a database or of their environment."
  }

  assert {
    condition     = output.commands == ""
    error_message = "Production's run would find an operator's command."
  }
}

# The module with the switch off, even when a sign-in name is given: nothing of #434 is planned.
run "off_means_absent" {
  command = plan

  module {
    source = "../../modules/platform"
  }

  variables {
    project_id      = "example"
    environment     = "production"
    identity        = false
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
