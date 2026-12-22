# The production environment's server project (#449). Applied by Cloud Build, never by hand:
# cloud/deploy/steps/infra.sh runs `tofu apply` here as the first step of every run.

terraform {
  required_version = "~> 1.13"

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

variable "recovery_vault_enabled" {
  description = "Enable the independently provisioned Osaka vault after the administrator verifies its grants."
  type        = bool
  default     = false
}

locals {
  project_id = "inferno-racing-prod"
}

provider "google" {
  project = local.project_id
}

provider "google-beta" {
  project               = local.project_id
  billing_project       = local.project_id
  user_project_override = true
}

module "platform" {
  source = "../../modules/platform"

  project_id  = local.project_id
  environment = "production"

  hosting_domains = [
    { name = "inferno.racing" },
    { name = "www.inferno.racing", redirect_target = "inferno.racing" },
  ]

  identity = true
  sign_in_domains = [
    { name = "auth.inferno.racing" },
  ]

  database_tier = "db-f1-micro"

  recovery_vault_ledger       = var.recovery_vault_enabled ? "inferno-racing-vault-ledger" : ""
  recovery_vault_operator_log = var.recovery_vault_enabled ? "inferno-racing-vault-operator-log" : ""

  # Keep the pre-provisioned secret independently of the identity switch (#433, ruling 85).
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
