# Applied manually by the dormant vault administrator (#433, rulings 45 and 114).
# A separate project, outside the production administrator's control.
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

locals {
  project_id    = "inferno-racing-vault"
  source_id     = "inferno-racing-prod"
  source_region = "asia-northeast1"
  region        = "asia-northeast2"

  apis = toset([
    "backupdr.googleapis.com",
    "cloudresourcemanager.googleapis.com",
    "iam.googleapis.com",
    "logging.googleapis.com",
    "monitoring.googleapis.com",
    "storagetransfer.googleapis.com",
    "workflows.googleapis.com",
    "workflowexecutions.googleapis.com",
    "cloudscheduler.googleapis.com",
  ])
}

provider "google" {
  project = local.project_id
}

variable "enable_transfers" {
  type        = bool
  default     = false
  description = "Enable the recurring pull and health checks after granting the vault agents access in production. Keep true once activated."
}

variable "notification_channel" {
  type        = string
  default     = ""
  description = "Resource name of the independently configured, verified email channel. Only the opaque channel ID is in state."

  validation {
    condition     = (!var.enable_transfers && var.notification_channel == "") || can(regex("^projects/inferno-racing-vault/notificationChannels/[0-9]+$", var.notification_channel))
    error_message = "Activate transfers and health monitoring only with a notification channel in the vault project."
  }
}

variable "backup_lock_time" {
  type        = string
  default     = null
  description = "RFC3339 effective time for the irreversible Backup and DR retention lock. Set only after owner-approved rehearsals."
}

variable "lock_object_retention" {
  type        = bool
  default     = false
  description = "Irreversibly lock the GCS retention policies after rehearsal."
}

data "google_project" "vault" {
  project_id = local.project_id
}

resource "google_project_service" "api" {
  for_each = local.apis

  project            = local.project_id
  service            = each.key
  disable_on_destroy = false
}

# Backups with enforced retention get an automatic Google-managed lien. This additional
# independent lien protects the project even before the first backup, including its GCS copies.
resource "google_resource_manager_lien" "vault" {
  parent       = "projects/${data.google_project.vault.number}"
  restrictions = ["resourcemanager.projects.delete"]
  origin       = "inferno-recovery"
  reason       = "Independent production recovery copies"

  deletion_policy = "PREVENT"

  depends_on = [google_project_service.api]
}

resource "google_backup_dr_backup_vault" "main" {
  project                                    = local.project_id
  location                                   = local.region
  backup_vault_id                            = "inferno-main"
  backup_minimum_enforced_retention_duration = "1209600s" # 14 days
  # Independent accounts may have different organizations. IAM controls source and restore
  # access, and no production user has administrative rights in this project.
  access_restriction           = "UNRESTRICTED"
  backup_retention_inheritance = "INHERIT_VAULT_RETENTION"
  effective_time               = var.backup_lock_time

  deletion_policy = "PREVENT"

  depends_on = [google_project_service.api]
}

# Cloud SQL requires the backup plan's region to match the source instance, even though
# its backups are kept in a different region. Twice a day gives margin for the 24-hour RPO.
resource "google_backup_dr_backup_plan" "main" {
  project        = local.project_id
  location       = local.source_region
  backup_plan_id = "production-main"
  backup_vault   = google_backup_dr_backup_vault.main.id
  resource_type  = "sqladmin.googleapis.com/Instance"

  log_retention_days                  = 7
  max_custom_on_demand_retention_days = 14

  backup_rules {
    rule_id               = "twice-daily"
    backup_retention_days = 14

    standard_schedule {
      recurrence_type  = "HOURLY"
      hourly_frequency = 12
      time_zone        = "UTC"

      backup_window {
        start_hour_of_day = 0
        end_hour_of_day   = 24
      }
    }
  }

  deletion_policy = "PREVENT"
}

output "backup_plan" {
  value = google_backup_dr_backup_plan.main.id
}

output "backup_vault_agent" {
  value = google_backup_dr_backup_vault.main.service_account
}

output "transfer_agent" {
  value = data.google_storage_transfer_project_service_account.vault.member
}
