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

  project_id  = local.project_id
  environment = "staging"

  # Staging's name (#449 A3). The owner makes the DNS records that
  # infra/bootstrap/dns_records.sh lists; until then Hosting holds the name and serves nothing at it.
  hosting_domains = [
    { name = "staging.inferno.racing" },
  ]

  # Everything #434 adds is built here first (#433, ruling 57).
  identity = true

  # Staging's sign-in host (#433, ruling 61), and its relying-party ID. Not under production's
  # auth.inferno.racing: a name there would be inside production's relying-party ID.
  sign_in_domains = [
    { name = "auth.staging.inferno.racing" },
  ]

  # Production's Cloud Run service agent and its pipeline, which take the image staging ran from
  # this repository (#449 A2). Production builds nothing.
  image_readers = [
    "serviceAccount:service-113795248249@serverless-robot-prod.iam.gserviceaccount.com",
    "serviceAccount:pipeline@inferno-racing-prod.iam.gserviceaccount.com",
  ]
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
