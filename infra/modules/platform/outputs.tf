output "service_url" {
  description = "The service's own run.app address."
  value       = google_cloud_run_v2_service.server.uri
}

output "image_repository" {
  description = "Where the server's images are pushed: <this>/server:<commit>."
  value       = "${google_artifact_registry_repository.images.location}-docker.pkg.dev/${var.project_id}/${google_artifact_registry_repository.images.repository_id}"
}

output "hosting_url" {
  description = "The Hosting site's own address."
  value       = google_firebase_hosting_site.site.default_url
}


output "services" {
  description = "The Cloud Run services a run deploys, checks and moves traffic to, in that order."
  value = join(" ", concat(
    ["server"],
    [for service in google_cloud_run_v2_service.sign_in : service.name],
    [for service in google_cloud_run_v2_service.master : service.name],
    [for service in google_cloud_run_v2_service.parser : service.name],
    [for service in google_cloud_run_v2_service.worker : service.name],
  ))
}

output "private" {
  description = "The services that answer only an account Cloud Run knows (imports.tf), whose check a run makes with an identity token; empty where imports are off."
  value = join(" ", concat(
    [for service in google_cloud_run_v2_service.parser : service.name],
    [for service in google_cloud_run_v2_service.worker : service.name],
  ))
}

output "iap" {
  description = "The services behind Identity-Aware Proxy (master.tf), whose check a run makes with a token IAP takes; empty where the switch is off."
  value       = join(" ", [for service in google_cloud_run_v2_service.master : service.name])
}

output "sites" {
  description = "The Hosting sites a run releases, each as <the service it is in front of>=<site id>."
  value       = join(" ", [for service, site in local.sites : "${service}=${site}"])
}

output "sign_in_domains" {
  description = "The custom domains attached to the sign-in Hosting site."
  value       = values(google_firebase_hosting_custom_domain.sign_in)[*].custom_domain
}

output "database" {
  description = "The main database's instance, as Cloud Run names it for its socket (<project>:<region>:<instance>); empty where the environment has none."
  value       = join("", [for instance in google_sql_database_instance.main : instance.connection_name])
}

output "settings" {
  description = "What each service's revisions are told of the database, environment, upload activation and (the sign-in service's) mail key, as <service>=<NAME=value,NAME=value>, which the deploy step sets with the image; empty where the switch is off."
  value = join(" ", [
    for service in concat(["server", "signin", "master"], local.raw_store_enabled ? ["worker"] : []) :
    "${service}=${join(",", [for name, value in local.service_settings[service] : "${name}=${value}"])}"
    if contains(keys(local.service_settings), service)
  ])
}

output "mail_key_secret" {
  description = "Where the mail key is kept (sign_in.tf), as the secret's resource name, where the environment has its slot: with the switch on, or asked for by `mail_key` ahead of it. Empty where it has none. Read by the environments' tests, never by a run."
  value       = local.mail_key_secret
}

output "ledger_bucket" {
  description = "The ledger's bucket (ledger.tf); empty where the switch is off."
  value       = join("", google_storage_bucket.ledger[*].name)
}

output "commands" {
  description = "The operator's commands (#434 B9), each a Cloud Run job updated after the services serve the new image. Empty where the switch is off."
  value       = join(" ", keys(google_cloud_run_v2_job.command))
}

output "scheduled" {
  description = "The jobs started on a schedule (#434 B8), each a Cloud Run job that a run gives its image once the services serve it; empty where the switch is off."
  value       = join(" ", [for job in google_cloud_run_v2_job.jobs : job.name])
}

output "raw_bucket" {
  description = "The raw upload bucket (raw.tf); empty outside staging with identity on. Read by the plan tests to verify staging upload activation."
  value       = join("", google_storage_bucket.raw[*].name)
}
