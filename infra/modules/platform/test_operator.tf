# The operator that automated tests act as (#976): a service account used for nothing else, in staging
# only, where the master tool admits one (cloud/Master/IapAssertion.cs, MayOperate). It has the two
# grants the pipeline has in master.tf: it passes IAP to the master tool and signs its own token for it.
locals {
  test_operator_enabled = var.identity && var.environment == "staging"
}

resource "google_service_account" "test_operator" {
  count = local.test_operator_enabled ? 1 : 0

  project      = var.project_id
  account_id   = "test-operator"
  display_name = "The tests' operator"
}

resource "google_iap_web_cloud_run_service_iam_member" "test_operator_through_iap" {
  count = local.test_operator_enabled ? 1 : 0

  project                = data.google_project.master[0].number
  location               = var.region
  cloud_run_service_name = google_cloud_run_v2_service.master[0].name
  role                   = "roles/iap.httpsResourceAccessor"
  member                 = "serviceAccount:${google_service_account.test_operator[0].email}"
}

# The acceptance run (#979) acts as it from GitHub Actions: the staging deploy's workflow file as
# master has it, and no other, may ask for this account's tokens. The pool and what it maps are the
# bootstrap's (infra/bootstrap/bootstrap.sh).
resource "google_service_account_iam_member" "staging_workflow_acts_as_test_operator" {
  count = local.test_operator_enabled ? 1 : 0

  service_account_id = "projects/${var.project_id}/serviceAccounts/${google_service_account.test_operator[0].email}"
  role               = "roles/iam.workloadIdentityUser"
  member = join("/", [
    "principalSet://iam.googleapis.com/projects/${data.google_project.master[0].number}/locations/global/workloadIdentityPools/github",
    "attribute.workflow_ref/m3rlin45/motorsports_data_notebook/.github/workflows/cloud-deploy-staging.yml@refs/heads/master",
  ])
}

resource "google_service_account_iam_member" "test_operator_signs_as_itself" {
  count = local.test_operator_enabled ? 1 : 0

  service_account_id = "projects/${var.project_id}/serviceAccounts/${google_service_account.test_operator[0].email}"
  role               = "roles/iam.serviceAccountTokenCreator"
  member             = "serviceAccount:${google_service_account.test_operator[0].email}"
}
