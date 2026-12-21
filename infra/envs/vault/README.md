# Production recovery vault (#435)

This root is applied by the dormant vault administrator. It has its own Google Cloud
project, payment method and state bucket. It uses the Osaka region (`asia-northeast2`)
for storage and the Tokyo region (`asia-northeast1`) for the plan
to be attached to Cloud SQL `main`. No staging resources are included. The root creates no
standing database, VM, service or pipeline.

The owner must still verify independence, service compatibility, live restore results,
cost and alert delivery, then authorize irreversible retention locking and decide whether
recovery is ready before inviting outsiders. The offline/GCP-loss recovery is #914.

## Local checks

Run `just cloud-infra-check` from the repository root before applying any plan.
This initializes OpenTofu without a remote backend, validates the staging,
production and vault configurations, and tests mocked plans. The vault tests
check backup location and retention, private buckets, create-only producer
access and the optional hourly transfers. The checks require OpenTofu and
ShellCheck locally and use no live cloud resources or credentials.

## Resources and authority

| Resource | Protection and access |
|---|---|
| Backup vault `inferno-main` | 14 days of minimum enforced retention, protected by a project lien. Plan `production-main` takes incremental backups every 12 hours after the initial full backup. Tokyo PITR logs are kept 7 days. |
| `inferno-racing-vault-ledger` | 365-day retention, lifecycle expiry after 366 days |
| `inferno-racing-vault-operator-log` | 180-day retention, lifecycle expiry after 181 days |
| `inferno-racing-vault-rehearsals` | Owner's rehearsal evidence, 365-day retention |

The two copies grant direct object creation to production `signin` only. Once
`enable_transfers` is set, hourly Storage Transfer Service pulls use the vault project's
own service agent with no source or destination deletion and no overwrites. Ledger copies gain an
`archive/` prefix so a pull cannot populate the direct `security/` namespace. Operator-log
objects retain their names. Retention in each vault bucket begins when an object arrives.

Storage Transfer Service is asynchronous, and can skip an existing name. Compare source
and vault names (after removing the ledger prefix) and hashes. A successful pull cannot
prove that the original database completed every security mutation or that an absent
object was never written. Restore still needs independent ledger coverage and replay.

The primary project's pipeline and owner get no vault administration, state, impersonation,
restore or billing rights. The production owner separately grants the backup vault agent
`roles/backupdr.cloudSqlOperator` in production, and the transfer agent
`roles/storage.legacyBucketReader` and `roles/storage.objectViewer` on the corresponding
production buckets. Enable the pulls only after verifying those grants. Direct ledger
recording, status monitoring, recovery procedures and live acceptance checks follow in #435.

The Backup and DR access restriction allows independent organizations for backup and
recovery. Actual access still requires IAM. This setting is chosen at vault creation.
Cloud SQL uses Google-managed encryption, so no Tokyo-only CMEK is necessary for a full
Osaka restore. See [vault location compatibility and retention](https://docs.cloud.google.com/backup-disaster-recovery/docs/concepts/backup-vault).
