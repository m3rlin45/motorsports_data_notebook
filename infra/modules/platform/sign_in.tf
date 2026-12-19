# What #434 adds to an environment, all of it behind one switch (var.identity; #433, ruling 57).
#
# Today that is the sign-in service, the Hosting site in front of it and the operator's commands
# (#434 B2, B9, B10). With the switch off nothing in this file exists: it is absent from the plan,
# not declared and disabled, so a second plan stays clean, and the run takes no step for it (the
# module's `services`, `sites` and `commands` outputs are what the steps read). The one exception
# is the mail key's slot, which `mail_key` asks for ahead of the switch (below).
#
# The service and the site have the shapes of the web server's and of its site (main.tf).

# The sign-in service runs as an account of its own. It has no roles but the two that let it sign
# in to the database (database.tf), and the right to read the mail key's secret, on that secret
# alone (below).
resource "google_service_account" "sign_in" {
  count = var.identity ? 1 : 0

  project      = var.project_id
  account_id   = "signin"
  display_name = "The sign-in service (no roles)"
}

# --- Mail (#434, slice 5) ------------------------------------------------------------------------
#
# Mail is sent through Resend (cloud/SignIn/ResendMail.cs) from the environment's sender
# (cloud/Service/Deployment.cs), with a key that may only send, and only from the environment's own
# sending domain. The key is the system's one secret, and it is kept in Secret Manager and nowhere
# else: never in the repository, this state, an environment variable, a job's arguments or a log.
# What is declared here is the secret's container alone, with no version: a version declared in
# OpenTofu would put the key's value in the state. The owner adds the key by hand
# (infra/bootstrap/mail_key.sh), and the program reads the latest version at its first send, with
# its own account's token. What a program is told is the secret's resource name, MAIL_KEY_SECRET.
# (infra/bootstrap/mail_key_test.sh holds every file here to declaring no version, in any form.)
#
# The slot (the API and the secret's container) is there where the switch is on, or where
# `mail_key` asks for it with the switch off, so that the owner can put an environment's key in
# before its switch: production's (envs/production/main.tf). Everything else of mail (the grant,
# what a program is told, the jobs) is behind the switch alone, so with the switch off nothing
# reads the key and nothing can prove it. Both keep `count`, so that staging's addresses
# (mail_key[0]) never move: its secret holds the real key and is kept from deletion.

# The API is switched on with the secret's slot, not for every environment (main.tf's list is).
resource "google_project_service" "mail_key" {
  count = (var.identity || var.mail_key) ? 1 : 0

  project = var.project_id
  service = "secretmanager.googleapis.com"

  # An API is never switched off by removing it from here: that is done by hand, knowingly.
  disable_on_destroy = false
}

resource "google_secret_manager_secret" "mail_key" {
  count = (var.identity || var.mail_key) ? 1 : 0

  project   = var.project_id
  secret_id = "resend-api-key"

  replication {
    auto {}
  }

  # It holds the owner's key: OpenTofu does not delete it.
  deletion_protection = true

  depends_on = [google_project_service.mail_key]
}

# The one grant on the key: the sign-in service's account may read it, on this secret alone and on
# no other, and no project-wide grant gives it more. (The project's Owner can read any secret:
# the owner's login and the pipeline.) Behind the switch alone: it names the sign-in service's
# account, which an environment has only with the switch on.
resource "google_secret_manager_secret_iam_member" "sign_in_reads_mail_key" {
  count = var.identity ? 1 : 0

  project   = var.project_id
  secret_id = google_secret_manager_secret.mail_key[0].secret_id
  role      = "roles/secretmanager.secretAccessor"
  member    = "serviceAccount:${google_service_account.sign_in[0].email}"
}

locals {
  # Where the mail key is kept, the secret's resource name, where the environment has the slot;
  # nothing where it has none. Made of what is known before an apply, so that a plan shows it
  # whole (the module's `mail_key_secret` output; envs/*/tests hold each environment to it).
  mail_key_secret = join("", [for secret in google_secret_manager_secret.mail_key : "projects/${var.project_id}/secrets/${secret.secret_id}"])

  # What the sign-in service's program is told of mail (cloud/SignIn/MailKeySecret.cs): where the
  # key is kept. A service's revisions by the deploy step, a command by its job, as the database's
  # settings are (database.tf, program_settings).
  mail_settings = var.identity ? { MAIL_KEY_SECRET = local.mail_key_secret } : {}
}

resource "google_cloud_run_v2_service" "sign_in" {
  count = var.identity ? 1 : 0

  project  = var.project_id
  location = var.region
  name     = "signin"

  # Open to the public, as the web server is, by the same switch (main.tf).
  ingress              = "INGRESS_TRAFFIC_ALL"
  invoker_iam_disabled = true

  # The service holds nothing; the pipeline's identity may replace it.
  deletion_protection = false

  template {
    service_account = google_service_account.sign_in[0].email

    scaling {
      min_instance_count = 0
      max_instance_count = 2
    }

    containers {
      # Google's sample container, until the first run of the pipeline deploys the image and the
      # command that makes it the sign-in service (see ignore_changes).
      image = "us-docker.pkg.dev/cloudrun/container/hello"

      resources {
        limits = {
          cpu    = "1"
          memory = "512Mi"
        }
        cpu_idle          = true
        startup_cpu_boost = true
      }

    }
  }

  lifecycle {
    # The service does not start where it is told its environment and its database and not where
    # the mail key is kept (#434, slice 5): it is never planned without the key's slot and the
    # reference to it, whatever a later change to this file does to either.
    precondition {
      condition     = length(google_secret_manager_secret.mail_key) == 1 && local.mail_key_secret != "" && lookup(local.mail_settings, "MAIL_KEY_SECRET", "") == local.mail_key_secret
      error_message = "The sign-in service is planned without the mail key's slot, or without being told where it is kept: it would not start."
    }

    ignore_changes = [
      client,
      client_version,
      template[0].containers[0].args,
      template[0].containers[0].env,
      template[0].containers[0].image,
      template[0].containers[0].volume_mounts,
      template[0].labels,
      template[0].revision,
      template[0].volumes,
      traffic,
    ]
  }

  depends_on = [google_project_service.api]
}

# The sign-in host's site. A site's id is one name among every Firebase project there is and
# cannot be changed afterwards; it answers at <project>-auth.web.app. What it serves is
# cloud/signin_web/ and its rule in cloud/firebase.json, released by the pipeline.
resource "google_firebase_hosting_site" "sign_in" {
  provider = google-beta
  count    = var.identity ? 1 : 0

  project = var.project_id
  site_id = "${var.project_id}-auth"

  depends_on = [google_firebase_project.this]
}

resource "google_firebase_hosting_custom_domain" "sign_in" {
  provider = google-beta
  for_each = { for domain in var.sign_in_domains : domain.name => domain if var.identity }

  project         = var.project_id
  site_id         = google_firebase_hosting_site.sign_in[0].site_id
  custom_domain   = each.value.name
  redirect_target = each.value.redirect_target

  # The DNS records are made by the owner, later; an apply does not wait for them.
  wait_dns_verification = false
}

# The operator's commands (#434 B9, B10): programs of the sign-in service's code, each a Cloud Run
# job of the one image under the service's own account and database login, so that memberships
# keep one writer (#433, ruling 70): make-team; support-person, which keeps the support list a
# team lets Inferno Racing support in from; break-glass, which lets a person of that list into
# a team without its consent and writes the operator's log (operator_log.tf); and delete-team, which
# marks for deletion a team with no owner, or restores one it marked, and writes that log too. The
# owner may start one by a script under their Google login (infra/bootstrap/make_team.sh,
# support_person.sh, break_glass.sh, delete_team.sh), the fallback while one identity is the
# project's owner, giving it its arguments; the execution keeps them, which is where the owner's
# address stays (#434 B9).
# operator-action (slice 8, part C) is the one the master tool starts, with no arguments and
# nothing overridden (master.tf): it does the actions an operator approved there, by the same
# steps, writes the operator's log an entry of each, and the address stays in the action's row
# until the action ends, never in an execution. A run gives each job
# its image and its command once the services serve that image (cloud/deploy/steps/commands.sh);
# nothing starts one by itself.
#
# prove-mail is TEMPORARY (#434, slice 5): it proves in staging what the mail key can do
# (infra/bootstrap/prove_mail.sh), opens no database, and stays until production's switch decides
# whether production's key is proved with it.
resource "google_cloud_run_v2_job" "command" {
  for_each = var.identity ? toset(["break-glass", "delete-team", "make-team", "operator-action", "prove-mail", "support-person"]) : toset([])

  project  = var.project_id
  location = var.region
  name     = each.key

  # The job holds nothing; the pipeline's identity may replace it.
  deletion_protection = false

  template {
    template {
      service_account = google_service_account.sign_in[0].email

      # A command that failed is not run again by itself: it is one transaction, and its refusal
      # is for the person who started it to read.
      max_retries = 0
      timeout     = "300s"

      containers {
        # Google's sample job, until a run sets the image and the command (see ignore_changes).
        image = "us-docker.pkg.dev/cloudrun/container/job"

        resources {
          limits = {
            cpu    = "1"
            memory = "512Mi"
          }
        }

        # The database, the sign-in service's login, the environment's name and where the mail key
        # is kept: make-team mails the owner's invitation with the environment's key and refuses
        # without either (cloud/SignIn/MakeTeamCommand.cs), and prove-mail runs in staging alone.
        # Every command is told the same.
        dynamic "env" {
          for_each = local.program_settings["signin"]

          content {
            name  = env.key
            value = env.value
          }
        }

        # The operator's log's bucket, which break-glass writes its entries to,
        # support-person remove an entry of each break-glass it ends, and delete-team one of
        # each mark and restore
        # (cloud/SignIn/OperatorLog.cs); told to every command, as the rest is.
        env {
          name  = "INFERNO_OPERATOR_LOG"
          value = google_storage_bucket.operator_log[0].name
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
    google_secret_manager_secret_iam_member.sign_in_reads_mail_key,
    google_sql_user.login,
    google_storage_bucket_iam_member.sign_in_writes_operator_log,
  ]
}
