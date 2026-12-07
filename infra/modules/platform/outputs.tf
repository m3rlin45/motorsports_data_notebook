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

output "hosting_dns_records" {
  description = "For each custom domain, the DNS records Hosting asks for and their state (#449 A3)."
  value = {
    for name, domain in google_firebase_hosting_custom_domain.domain : name => {
      host_state      = domain.host_state
      ownership_state = domain.ownership_state
      cert_state      = try(domain.cert[0].state, null)
      desired = flatten([
        for update in domain.required_dns_updates : [
          for set in update.desired : [
            for record in set.records : {
              name   = record.domain_name
              type   = record.type
              value  = record.rdata
              action = record.required_action
            }
          ]
        ]
      ])
    }
  }
}
