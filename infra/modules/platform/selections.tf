# The server exports partial recordings here. Never allow it to replace imported samples.
resource "google_storage_bucket" "selections" {
  count = local.telemetry ? 1 : 0

  project  = var.project_id
  name     = "${var.project_id}-selections"
  location = var.region

  uniform_bucket_level_access = true
  public_access_prevention    = "enforced"

  soft_delete_policy {
    retention_duration_seconds = 0
  }

  lifecycle_rule {
    action {
      type = "Delete"
    }
    condition {
      age = 1
    }
  }
}

resource "google_project_iam_custom_role" "selection" {
  for_each = local.telemetry ? {
    selectionExport = ["storage.objects.create", "storage.objects.delete", "storage.objects.list"]
    selectionSource = ["bigquery.tables.export"]
    parquetSign     = ["iam.serviceAccounts.signBlob"]
    parquetGet      = ["storage.objects.get"]
  } : {}

  project     = var.project_id
  role_id     = each.key
  title       = each.key
  permissions = each.value
  depends_on  = [google_project_service.imports]
}

resource "google_storage_bucket_iam_member" "server_exports" {
  count = local.telemetry ? 1 : 0

  bucket = google_storage_bucket.selections[0].name
  role   = google_project_iam_custom_role.selection["selectionExport"].name
  member = "serviceAccount:${google_service_account.server.email}"
}

# signBlob can delegate the signer's own authority. Give it only named-object reads.
resource "google_service_account" "parquet_reader" {
  count = local.telemetry ? 1 : 0

  project      = var.project_id
  account_id   = "parquet-reader"
  display_name = "Read one Parquet object by signed URL"
}

resource "google_service_account_iam_member" "server_signs_parquet" {
  count = local.telemetry ? 1 : 0

  service_account_id = "projects/${var.project_id}/serviceAccounts/${google_service_account.parquet_reader[0].email}"
  role               = google_project_iam_custom_role.selection["parquetSign"].name
  member             = "serviceAccount:${google_service_account.server.email}"
}

resource "google_storage_bucket_iam_member" "signer" {
  for_each = local.telemetry ? {
    published_samples_only = { bucket = google_storage_bucket.samples[0].name, suffix = "/samples.parquet" }
    selection_shards_only  = { bucket = google_storage_bucket.selections[0].name, suffix = ".parquet" }
  } : {}

  bucket = each.value.bucket
  role   = google_project_iam_custom_role.selection["parquetGet"].name
  member = "serviceAccount:${google_service_account.parquet_reader[0].email}"
  condition {
    title      = each.key
    expression = "resource.name.startsWith('projects/_/buckets/${each.value.bucket}/objects/t/') && resource.name.endsWith('${each.value.suffix}')"
  }
}

# Only the fixed EXPORT DATA job reads the sample table for export.
resource "google_project_iam_member" "server_exports_samples" {
  count = local.telemetry ? 1 : 0

  project = var.project_id
  role    = google_project_iam_custom_role.selection["selectionSource"].name
  member  = "serviceAccount:${google_service_account.server.email}"
  condition {
    title      = "sample_file_only"
    expression = "resource.type == 'bigquery.googleapis.com/Table' && resource.name.startsWith('projects/${var.project_id}/datasets/team_') && resource.name.endsWith('/tables/sample_file')"
  }
}
