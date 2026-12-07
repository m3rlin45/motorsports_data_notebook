variable "project_id" {
  description = "The environment's server project."
  type        = string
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
    the site is disabled until the operator turns it back on. 10 GB is about $1.50 of transfer.
    Lowered in staging to test the switch.
  EOT
  type        = number
  default     = 10000000000
}
