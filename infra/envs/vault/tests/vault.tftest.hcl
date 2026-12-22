mock_provider "google" {
  mock_data "google_project" {
    defaults = { number = "123456789012" }
  }
}

run "production_root" {
  command = plan

  variables {
    notification_channel = "projects/inferno-racing-vault/notificationChannels/12345"
  }

  assert {
    condition     = output.ledger_bucket == "inferno-racing-vault-ledger"
    error_message = "The independent root creates the production ledger bucket."
  }
}
