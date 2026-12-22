terraform {
  required_version = "~> 1.13"

  required_providers {
    google = {
      source  = "hashicorp/google"
      version = "~> 8.12"
    }
  }
}

variable "project_id" {
  type        = string
  description = "The independent Osaka vault project."
}

variable "source_id" {
  type        = string
  description = "The Tokyo project whose Cloud SQL main instance is protected."
}

variable "staging" {
  type        = bool
  description = "Staging has shorter bucket retention, no retention lock and no rehearsal report check."
}

variable "enable_monitoring" {
  type        = bool
  default     = true
  description = "Keep independent backup health monitoring on. Disable explicitly only during maintenance."
}

variable "notification_channel" {
  type        = string
  default     = ""
  description = "Full resource name of the owner's verified email channel in this vault project."

  validation {
    condition = (
      (!var.enable_monitoring && var.notification_channel == "")
      || can(regex("^projects/${var.project_id}/notificationChannels/[0-9]+$", var.notification_channel))
    )
    error_message = "Set the verified email notification channel in this vault project when monitoring is enabled."
  }
}

variable "backup_lock_time" {
  type        = string
  default     = null
  description = "RFC3339 effective time for the irreversible retention lock, set only after owner-approved production rehearsals."

  validation {
    condition     = !var.staging || var.backup_lock_time == null
    error_message = "Staging backup retention must remain unlocked."
  }
}

variable "lock_object_retention" {
  type        = bool
  default     = false
  description = "Irreversibly lock bucket retention policies after owner-approved production rehearsals."

  validation {
    condition     = !var.staging || !var.lock_object_retention
    error_message = "Staging bucket retention must remain unlocked."
  }
}

locals {
  project_id    = var.project_id
  source_id     = var.source_id
  source_region = "asia-northeast1"
  region        = "asia-northeast2"

  apis = toset([
    "backupdr.googleapis.com",
    "cloudresourcemanager.googleapis.com",
    "iam.googleapis.com",
    "logging.googleapis.com",
    "monitoring.googleapis.com",
    "storage.googleapis.com",
    "workflows.googleapis.com",
    "workflowexecutions.googleapis.com",
    "cloudscheduler.googleapis.com",
  ])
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
# lien protects the independent project even before the first backup.
resource "google_resource_manager_lien" "vault" {
  parent       = "projects/${data.google_project.vault.number}"
  restrictions = ["resourcemanager.projects.delete"]
  origin       = "inferno-recovery"
  reason       = "Independent recovery copies"

  deletion_policy = "PREVENT"

  depends_on = [google_project_service.api]
}

resource "google_backup_dr_backup_vault" "main" {
  project                                    = local.project_id
  location                                   = local.region
  backup_vault_id                            = "inferno-main"
  backup_minimum_enforced_retention_duration = "1209600s" # 14 days

  # Independent accounts may have different organizations. IAM controls source and restore access.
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
  backup_plan_id = var.staging ? "staging-main" : "production-main"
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

output "ledger_bucket" {
  value = google_storage_bucket.copies["ledger"].name
}
