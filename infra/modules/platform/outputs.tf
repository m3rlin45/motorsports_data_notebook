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
