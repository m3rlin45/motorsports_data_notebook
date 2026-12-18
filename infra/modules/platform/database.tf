# The main database (#434 B10; #433, rulings 60 and 69), behind production's switch like the rest
# of what #434 adds (var.identity; sign_in.tf): with the switch off there is no instance, no
# database and no Cloud SQL API in the plan.
#
# One instance holds the accounts, the registry and every team's rows. Nothing here holds a
# password: the built-in user is given none, and every login is a service account signing in with
# its own token.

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

# --- The logins ---------------------------------------------------------------------------------

# Two accounts that exist only to sign in to the database, each from one step of a run (#434 B4;
# #433, ruling 73). They are apart so that the one that applies the migration files cannot make
# a role: the database refuses it, whatever a file says.
resource "google_service_account" "setup" {
  count = var.identity ? 1 : 0

  project = var.project_id
  # An account's id has six characters at least.
  account_id   = "dbsetup"
  display_name = "The guard step: sets the database's roles"
}

resource "google_service_account" "migrator" {
  count = var.identity ? 1 : 0

  project      = var.project_id
  account_id   = "migrator"
  display_name = "The migrate step: owns the database's tables"
}

locals {
  # Every program that signs in to the database, by the name the steps and the roles script know
  # it by, with its service account. Empty where the environment has no database.
  database_accounts = var.identity ? {
    setup    = google_service_account.setup[0].email
    migrator = google_service_account.migrator[0].email
    server   = google_service_account.server.email
    signin   = google_service_account.sign_in[0].email
    jobs     = google_service_account.jobrunner[0].email
    master   = google_service_account.master[0].email
  } : {}

  # A service account's name as a database user: its address without the last part.
  database_users = {
    for program, account in local.database_accounts : program => trimsuffix(account, ".gserviceaccount.com")
  }

  # What an account needs to sign in: to reach the instance through Google's proxy, and to be
  # let in as itself. Neither lets it change the instance, and what it may do inside the
  # database is the roles script's (cloud/Schema/Roles.cs), not an access rule.
  database_access = ["roles/cloudsql.client", "roles/cloudsql.instanceUser"]

  # What a program is told of the database (cloud/Data/DatabaseSettings.cs), beside its own login.
  database_settings = var.identity ? {
    DATABASE_INSTANCE = google_sql_database_instance.main[0].connection_name
    DATABASE_NAME     = google_sql_database.main[0].name
  } : {}

  # What each program that signs in is told of the database and of the environment
  # (cloud/Service/Deployment.cs; the environment's name is behind the same switch), and the
  # sign-in service's program where the mail key is kept (sign_in.tf): a service's revisions by
  # the deploy step (the `settings` output), an operator's command by its job (sign_in.tf), the
  # job runner by its job (jobs.tf), the master tool's command by its job (master.tf).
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

# Each account as a database user with no password. The setup login alone is put in Cloud SQL's
# admin role, which can make roles and is not a superuser; the others start with nothing and get
# what the roles script gives them.
resource "google_sql_user" "login" {
  for_each = local.database_users

  project  = var.project_id
  instance = google_sql_database_instance.main[0].name
  name     = each.value
  type     = "CLOUD_IAM_SERVICE_ACCOUNT"

  database_roles = each.key == "setup" ? ["cloudsqlsuperuser"] : []
}

# --- The run's two steps on the database, as jobs ----------------------------------------------

# `guard` and `migrate` (#434 B10), each a job of the one image under its own login. A run sets
# the image and the command and starts the job (cloud/deploy/steps/lib.sh, run_job); nothing
# else starts one.
resource "google_cloud_run_v2_job" "database_step" {
  for_each = var.identity ? { guard = "setup", migrate = "migrator" } : {}

  project  = var.project_id
  location = var.region
  name     = each.key

  # The job holds nothing; the pipeline's identity may replace it.
  deletion_protection = false

  template {
    template {
      service_account = local.database_accounts[each.value]

      # A step that failed is not run again by itself: it failed for a reason a person reads.
      max_retries = 0
      timeout     = "600s"

      containers {
        # Google's sample job, until a run sets the image and the command (see ignore_changes).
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
            # Both steps are told every login: the guard holds them to the roles script, and the
            # migration's catalog test reads the same script at the end of every deploy.
            {
              DATABASE_ADMIN_ROLE     = "cloudsqlsuperuser"
              DATABASE_LOGIN_SETUP    = local.database_users["setup"]
              DATABASE_LOGIN_MIGRATOR = local.database_users["migrator"]
              DATABASE_LOGIN_SERVER   = local.database_users["server"]
              DATABASE_LOGIN_SIGNIN   = local.database_users["signin"]
              DATABASE_LOGIN_JOBS     = local.database_users["jobs"]
              DATABASE_LOGIN_MASTER   = local.database_users["master"]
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
