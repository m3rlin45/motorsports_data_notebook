# The staging environment's server project (#449). Applied by Cloud Build, never by hand:
# cloud/deploy/steps/infra.sh runs `tofu apply` here as the first step of every run.

terraform {
  required_version = "~> 1.13"

  # Made once by infra/bootstrap/bootstrap.sh: versioned, in this environment's own project.
  backend "gcs" {
    bucket = "inferno-racing-staging-tofu-state"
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
  project_id = "inferno-racing-staging"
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

  project_id = local.project_id

  # Staging's name (#449 A3). The owner makes the DNS records that
  # infra/bootstrap/dns_records.sh lists; until then Hosting holds the name and serves nothing at it.
  hosting_domains = [
    { name = "staging.inferno.racing" },
  ]

  # Lowered to 20 MB for the test of the off switch (#449 A5), and put back to the default
  # (10 GB) by the change that records what the test measured.
  hosting_off_switch_bytes_per_day = 20000000

  # Added once production's project exists: its Cloud Run service agent and its pipeline, which
  # take the image staging ran from this repository (#449 A2).
  image_readers = []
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
