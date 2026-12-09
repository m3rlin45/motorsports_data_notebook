# The main database (#434 B10; #433, rulings 60 and 69), behind production's switch like the rest
# of what #434 adds (var.identity; sign_in.tf): with the switch off there is no instance, no
# database and no Cloud SQL API in the plan.
#
# One instance holds the accounts, the registry and every team's rows. Nothing here holds a
# password: the built-in user is given none, and every login is a service account signing in with
# its own token (the logins come with the steps that use them).

# The API is switched on with the instance, not for every environment (main.tf's list is).
resource "google_project_service" "database" {
  count = var.identity ? 1 : 0

  project = var.project_id
  service = "sqladmin.googleapis.com"

  disable_on_destroy = false
}

resource "google_sql_database_instance" "main" {
  count = var.identity ? 1 : 0

  project          = var.project_id
  region           = var.region
  name             = "main"
  database_version = "POSTGRES_18"

  # Neither OpenTofu nor the API deletes it: taking it away is two changes made knowingly.
  deletion_protection = true

  settings {
    # Written out: the smallest sizes are refused under the default edition.
    edition           = "ENTERPRISE"
    tier              = var.database_tier
    availability_type = "ZONAL"

    # The disk starts at the smallest there is (10 GB, the default, so that `disk_size` is not
    # declared: declared, a disk that has grown is a difference at the next plan) and grows by
    # itself up to a limit, past which someone has to look.
    disk_type             = "PD_SSD"
    disk_autoresize       = true
    disk_autoresize_limit = 20

    deletion_protection_enabled = true
    retain_backups_on_delete    = true

    # The instance has a public address and accepts no connection made to it directly: no
    # network is authorized, and a connection must come through Google's proxy, which is what
    # Cloud Run's own Cloud SQL socket is (owner, 2026-12-09: the socket, not a private address
    # and a network of our own). Who may use the proxy is an access rule of the project.
    connector_enforcement = "REQUIRED"

    ip_configuration {
      ipv4_enabled = true
      ssl_mode     = "ENCRYPTED_ONLY"
    }

    backup_configuration {
      enabled                        = true
      point_in_time_recovery_enabled = true
      # 03:00 in Tokyo.
      start_time                     = "18:00"
      transaction_log_retention_days = 7

      backup_retention_settings {
        retained_backups = 7
      }
    }

    # Wednesdays at 04:00 in Tokyo.
    maintenance_window {
      day  = 2
      hour = 19
    }

    # A service signs in with its service account's token.
    database_flags {
      name  = "cloudsql.iam_authentication"
      value = "on"
    }

    # Statement parameters are never logged, so that no token's hash reaches a log (#443 K10.1).
    database_flags {
      name  = "log_parameter_max_length"
      value = "0"
    }

    database_flags {
      name  = "log_parameter_max_length_on_error"
      value = "0"
    }
  }

  depends_on = [google_project_service.database]
}

# The one database of the instance. The built-in `postgres` database stays empty.
resource "google_sql_database" "main" {
  count = var.identity ? 1 : 0

  project  = var.project_id
  instance = google_sql_database_instance.main[0].name
  name     = "inferno"

  # OpenTofu never drops it: removed from here, it is left where it is.
  deletion_policy = "ABANDON"
}
