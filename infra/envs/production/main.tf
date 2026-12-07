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

  project_id = local.project_id

  # Added at the apex's cutover: inferno.racing, and www redirecting to it (#449 A3).
  hosting_domains = []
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

output "hosting_dns_records" {
  value = module.platform.hosting_dns_records
}
