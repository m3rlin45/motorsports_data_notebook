# Applied by the dormant vault administrator under an independent Google account.
terraform {
  required_version = "~> 1.13"

  backend "gcs" {
    bucket = "inferno-racing-vault-tofu-state"
    prefix = "vault"
  }

  required_providers {
    google = {
      source  = "hashicorp/google"
      version = "~> 8.12"
    }
  }
}

provider "google" {
  project = "inferno-racing-vault"
}

variable "enable_monitoring" {
  type    = bool
  default = true
}

variable "notification_channel" {
  type    = string
  default = ""
}

variable "backup_lock_time" {
  type    = string
  default = null
}

variable "lock_object_retention" {
  type    = bool
  default = false
}

variable "transfer_agent" {
  type    = string
  default = ""
}

module "vault" {
  source = "../../modules/vault"

  project_id            = "inferno-racing-vault"
  source_id             = "inferno-racing-prod"
  staging               = false
  enable_monitoring     = var.enable_monitoring
  notification_channel  = var.notification_channel
  backup_lock_time      = var.backup_lock_time
  lock_object_retention = var.lock_object_retention
  transfer_agent        = var.transfer_agent
}

output "backup_plan" {
  value = module.vault.backup_plan
}

output "backup_vault_agent" {
  value = module.vault.backup_vault_agent
}
