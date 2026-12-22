mock_provider "google" {
  mock_data "google_project" {
    defaults = { number = "123456789012" }
  }
}

run "staging_root" {
  command = plan

  variables {
    notification_channel = "projects/inferno-racing-staging-vault/notificationChannels/12345"
  }

  assert {
    condition     = output.ledger_bucket == "inferno-racing-staging-vault-ledger"
    error_message = "The staging root creates its own ledger bucket."
  }
}
