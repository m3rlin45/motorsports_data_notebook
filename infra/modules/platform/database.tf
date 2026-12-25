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

  deletion_protection = true

  settings {
    edition           = "ENTERPRISE"
    tier              = var.database_tier
    availability_type = "ZONAL"

    disk_type             = "PD_SSD"
    disk_size             = 10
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
      start_time                     = "18:00"
      transaction_log_retention_days = 7

      backup_retention_settings {
        retained_backups = 7
      }
    }

    maintenance_window {
      day  = 2
      hour = 19
    }

    database_flags {
      name  = "cloudsql.iam_authentication"
      value = "on"
    }

    # Keep statement parameters, including token hashes, out of the database log.
    database_flags {
      name  = "log_parameter_max_length"
      value = "0"
    }

    database_flags {
      name  = "log_parameter_max_length_on_error"
      value = "0"
    }
  }

  # Keep the initial size at creation and let Cloud SQL manage subsequent growth.
  lifecycle {
    ignore_changes = [settings[0].disk_size]
  }

  depends_on = [google_project_service.database]
}

resource "google_sql_database" "main" {
  count = var.identity ? 1 : 0

  project  = var.project_id
  instance = google_sql_database_instance.main[0].name
  name     = "inferno"

  deletion_policy = "ABANDON"
}

# Two accounts that exist only to sign in to the database, each from one step of a run (#434 B4;
# #433, ruling 73). They are apart so that the one that applies the migration files cannot make
# a role: the database refuses it, whatever a file says.
resource "google_service_account" "setup" {
  count = var.identity ? 1 : 0

  project = var.project_id
  # Service account IDs must have at least six characters.
  account_id   = "dbsetup"
  display_name = "The guard step: sets the database's roles"
}

resource "google_service_account" "migrator" {
  count = var.identity ? 1 : 0

  project      = var.project_id
  account_id   = "migrator"
  display_name = "The migrate step: owns the database's tables"
}

# The import worker (#437): takes a queued file through the parser and into the team's dataset.
resource "google_service_account" "worker" {
  count = var.identity ? 1 : 0

  project      = var.project_id
  account_id   = "worker"
  display_name = "The import worker: parses and loads uploaded logs"
}

locals {
  database_accounts = var.identity ? {
    setup    = google_service_account.setup[0].email
    migrator = google_service_account.migrator[0].email
    server   = google_service_account.server.email
    signin   = google_service_account.sign_in[0].email
    jobs     = google_service_account.jobrunner[0].email
    master   = google_service_account.master[0].email
    worker   = google_service_account.worker[0].email
  } : {}

  database_users = {
    for program, account in local.database_accounts : program => trimsuffix(account, ".gserviceaccount.com")
  }

  database_access = ["roles/cloudsql.client", "roles/cloudsql.instanceUser"]

  database_settings = var.identity ? {
    DATABASE_INSTANCE = google_sql_database_instance.main[0].connection_name
    DATABASE_NAME     = google_sql_database.main[0].name
  } : {}

  program_settings = {
    for program, user in local.database_users : program => merge(
      local.database_settings,
      { DATABASE_USER = user },
      { INFERNO_ENVIRONMENT = var.environment },
      { for name, value in local.mail_settings : name => value if program == "signin" },
    )
  }
}

resource "google_project_iam_member" "database_access" {
  for_each = {
    for pair in setproduct(keys(local.database_accounts), local.database_access) :
    "${pair[0]} ${pair[1]}" => { program = pair[0], role = pair[1] }
  }

  project = var.project_id
  role    = each.value.role
  member  = "serviceAccount:${local.database_accounts[each.value.program]}"
}

resource "google_sql_user" "login" {
  for_each = local.database_users

  project  = var.project_id
  instance = google_sql_database_instance.main[0].name
  name     = each.value
  type     = "CLOUD_IAM_SERVICE_ACCOUNT"

  database_roles = each.key == "setup" ? ["cloudsqlsuperuser"] : []
}

# `guard` and `migrate` (#434 B10), each a job of the one image under its own login. A run sets
# the image and the command and starts the job (cloud/deploy/steps/lib.sh, run_job); nothing
# else starts one.
resource "google_cloud_run_v2_job" "database_step" {
  for_each = var.identity ? { guard = "setup", migrate = "migrator" } : {}

  project  = var.project_id
  location = var.region
  name     = each.key

  deletion_protection = false

  template {
    template {
      service_account = local.database_accounts[each.value]

      max_retries = 0
      timeout     = "600s"

      containers {
        image = "us-docker.pkg.dev/cloudrun/container/job"

        resources {
          limits = {
            cpu    = "1"
            memory = "512Mi"
          }
        }

        dynamic "env" {
          for_each = merge(
            local.database_settings,
            { DATABASE_USER = local.database_users[each.value] },
            {
              DATABASE_ADMIN_ROLE     = "cloudsqlsuperuser"
              DATABASE_LOGIN_SETUP    = local.database_users["setup"]
              DATABASE_LOGIN_MIGRATOR = local.database_users["migrator"]
              DATABASE_LOGIN_SERVER   = local.database_users["server"]
              DATABASE_LOGIN_SIGNIN   = local.database_users["signin"]
              DATABASE_LOGIN_JOBS     = local.database_users["jobs"]
              DATABASE_LOGIN_MASTER   = local.database_users["master"]
              DATABASE_LOGIN_WORKER   = local.database_users["worker"]
            },
          )

          content {
            name  = env.key
            value = env.value
          }
        }

        volume_mounts {
          name       = "cloudsql"
          mount_path = "/cloudsql"
        }
      }

      volumes {
        name = "cloudsql"

        cloud_sql_instance {
          instances = [google_sql_database_instance.main[0].connection_name]
        }
      }
    }
  }

  lifecycle {
    ignore_changes = [
      client,
      client_version,
      template[0].template[0].containers[0].args,
      template[0].template[0].containers[0].image,
      template[0].labels,
    ]
  }

  depends_on = [
    google_project_service.api,
    google_project_iam_member.database_access,
    google_sql_user.login,
  ]
}
