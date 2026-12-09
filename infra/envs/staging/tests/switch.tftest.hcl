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
}
mock_provider "google-beta" {}
mock_provider "time" {}

# Staging as it is declared (main.tf): what the run's steps will read.
run "staging_has_the_sign_in_host" {
  command = plan

  assert {
    condition     = output.services == "server signin"
    error_message = "Staging's run would not deploy the web server and then the sign-in service."
  }

  assert {
    condition     = output.sites == "server=inferno-racing-staging signin=inferno-racing-staging-auth"
    error_message = "Staging's run would not release the main site and the sign-in host's."
  }
}

# The module with the switch on: the off switch disables both sites, since its alert sums the
# project's bytes and names no site (#434 B10).
run "the_off_switch_covers_every_site" {
  command = plan

  module {
    source = "../../modules/platform"
  }

  variables {
    project_id      = "example"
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
