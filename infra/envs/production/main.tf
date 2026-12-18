# The production environment's server project (#449). Applied by Cloud Build, never by hand:
# cloud/deploy/steps/infra.sh runs `tofu apply` here as the first step of every run.

terraform {
  required_version = "~> 1.13"

  # Made once by infra/bootstrap/bootstrap.sh: versioned, in this environment's own project.
  backend "gcs" {
    bucket = "inferno-racing-prod-tofu-state"
    prefix = "platform"
  }

  required_providers {
    google = {
      source  = "hashicorp/google"
      version = "~> 8.12"
    }
    google-beta = {
      source  = "hashicorp/google-beta"
      version = "~> 8.12"
    }
    time = {
      source  = "hashicorp/time"
      version = "~> 0.13"
    }
  }
}

locals {
  project_id = "inferno-racing-prod"
}

provider "google" {
  project = local.project_id
}

# Firebase's APIs are billed to, and take their quota from, the project that calls them.
provider "google-beta" {
  project               = local.project_id
  billing_project       = local.project_id
  user_project_override = true
}

module "platform" {
  source = "../../modules/platform"

  project_id  = local.project_id
  environment = "production"

  # The apex's cutover (#449 A3): the product's site, and www redirecting to it. The owner makes
  # the DNS records that infra/bootstrap/dns_records.sh lists, in the order of the cutover's steps.
  hosting_domains = [
    { name = "inferno.racing" },
    { name = "www.inferno.racing", redirect_target = "inferno.racing" },
  ]

  # Production's switch (#433, ruling 57; #434 B10). Off, production has nothing #434 adds but the
  # mail key's slot (below): no sign-in service, no second site, no database, and its run takes no
  # step for them. This one line is turned on by the owner's word, with
  # `sign_in_domains = [{ name = "auth.inferno.racing" }]` beside it, once the whole of #434 works
  # in staging.
  identity = false

  # The mail key's slot ahead of the switch (the owner's word): Secret Manager's API and the empty
  # secret resend-api-key, so that production's key can be put in by hand
  # (infra/bootstrap/mail_key.sh production) when the owner is ready. It is the one thing of #434
  # production has before its switch, and nothing reads the key until then: the sign-in service's
  # grant on it, where a program is told it is, and the proof all come with the switch. Turned off
  # again with the switch still off it would plan the secret's deletion, which its protection
  # refuses.
  mail_key = true
}

output "service_url" {
  value = module.platform.service_url
}

output "image_repository" {
  value = module.platform.image_repository
}

output "hosting_url" {
  value = module.platform.hosting_url
}

# Read by the run's steps (cloud/deploy/steps/infra.sh).
output "services" {
  value = module.platform.services
}

output "sites" {
  value = module.platform.sites
}

output "database" {
  value = module.platform.database
}

output "settings" {
  value = module.platform.settings
}

output "commands" {
  value = module.platform.commands
}

output "scheduled" {
  value = module.platform.scheduled
}

output "iap" {
  value = module.platform.iap
}
