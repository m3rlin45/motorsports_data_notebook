variable "project_id" {
  description = "The environment's server project."
  type        = string
}

variable "environment" {
  description = <<-EOT
    The environment's name, staging or production. Where the switch is on, each service's
    revisions are told it (the `settings` output), and the service takes its addresses from a
    table compiled into the image by that name (cloud/Service/Deployment.cs): production runs
    staging's image, so nothing of an environment is compiled in under any other key, and nothing
    is read from a request.
  EOT
  type        = string

  validation {
    condition     = contains(["staging", "production"], var.environment)
    error_message = "The environment is staging or production: the image knows no other."
  }
}

variable "region" {
  description = "Where the service and the image repository are. Tokyo, for latency (#433, ruling 6)."
  type        = string
  default     = "asia-northeast1"
}

variable "hosting_domains" {
  description = <<-EOT
    The names Firebase Hosting serves the site at, beside its own web.app address (#449 A3).
    A name with a redirect_target answers with a redirect to that name and serves nothing itself.
    Adding a name here only asks Hosting for it: the owner then makes the DNS records that
    infra/bootstrap/dns_records.sh lists. (They are not an output: what Hosting asks for and the
    state of a name change by themselves, and an output that follows them makes every plan differ.)
  EOT
  type = list(object({
    name            = string
    redirect_target = optional(string)
  }))
  default = []
}

variable "identity" {
  description = <<-EOT
    The switch that holds an environment back from what #434 adds (#433, ruling 57; #434 B10):
    the sign-in service and its Hosting site today, the database and the steps that need it as
    they are built. Off, none of it is in the environment's plan, and its run takes no step for
    it, but for the mail key's slot where `mail_key` asks for it. Production runs staging's
    image at every release, so the image has to start and answer with the switch off.
  EOT
  type        = bool
  default     = false
}

variable "mail_key" {
  description = <<-EOT
    The environment keeps the mail key's secret although `identity` is off (sign_in.tf): Secret
    Manager's API and the secret's container, with no version, so that the owner can put the
    environment's key in by hand (infra/bootstrap/mail_key.sh) ahead of the switch. Nothing else
    of #434 comes with it: no service's account is granted the key (the project's Owner, the
    owner's login and the pipeline, can read any secret), no program is told where it is, and
    nothing can prove it until the switch is on. Where `identity` is on the slot is there
    whatever this says.
  EOT
  type        = bool
  default     = false
}

variable "sign_in_domains" {
  description = <<-EOT
    The names Firebase Hosting serves the sign-in host's site at, beside its own web.app address
    (#434 B2). Each is its environment's relying-party ID, so a name is not to be changed once a
    credential has been enrolled under it. Read only with `identity` on. As with hosting_domains,
    a name here only asks Hosting for it: the owner makes the DNS records that
    infra/bootstrap/dns_records.sh lists.
  EOT
  type = list(object({
    name            = string
    redirect_target = optional(string)
  }))
  default = []
}

variable "database_tier" {
  description = <<-EOT
    The main database's machine size (#434 B10). Read only with `identity` on. The default is
    shared-core (#433, ruling 60), with about 25 connections and outside Cloud SQL's SLA.
  EOT
  type        = string
  default     = "db-f1-micro"
}

variable "image_readers" {
  description = <<-EOT
    IAM members that may read this environment's image repository. Staging lists production's
    Cloud Run service agent and production's pipeline here: production runs the image staging ran,
    from staging's repository (#449 A2).
  EOT
  type        = list(string)
  default     = []
}

variable "hosting_off_switch_bytes_per_day" {
  description = <<-EOT
    The Hosting off switch (#449 A5): when Hosting has sent more than this many bytes in a day,
    over every site of the project together, every site is disabled until the operator turns
    them back on. 10 GB is about $1.50 of transfer. Lowered in staging to test the switch.
  EOT
  type        = number
  default     = 10000000000
}

variable "recovery_vault_ledger" {
  description = "Independent vault ledger bucket, enabled after independent provisioning and verification."
  type        = string
  default     = ""
}

variable "recovery_vault_operator_log" {
  description = "Independent operator log bucket, enabled with the vault ledger."
  type        = string
  default     = ""

  validation {
    condition     = (var.recovery_vault_ledger == "") == (var.recovery_vault_operator_log == "")
    error_message = "Enable the independent ledger and operator log together."
  }
}
