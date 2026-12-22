# Osaka recovery vaults

**No live evidence has been recorded here.** Start with the [staging validation checklist](../staging-vault/README.md). The [rollout decision](https://github.com/m3rlin45/motorsports_data_notebook/pull/923#issuecomment-7940088916) gates all application rework on passing phases 1 and 2. A failed, missing or inconclusive result stops progression.

Both roots use the [same module](../../modules/vault). Each protects its own Tokyo Cloud SQL `main` instance from an Osaka project. Neither runs a standby database. The vault and its monitoring ship before the writer.

| Setting | Staging | Production |
|---|---|---|
| Root | `infra/envs/staging-vault` | `infra/envs/vault` |
| Applies | Staging pipeline on merge | Dormant owner only |
| Source project | `inferno-racing-staging` | `inferno-racing-prod` |
| Vault project | `inferno-racing-staging-vault` | `inferno-racing-vault` |
| Tokyo plan | `staging-main` | `production-main` |
| Ledger bucket | `inferno-racing-staging-vault-ledger` | `inferno-racing-vault-ledger` |
| Object retention / lifecycle | 1 day unlocked / delete from day 43 | 42 days / delete from day 43 |
| Rehearsal reports | No report check | `inferno-racing-vault-rehearsals`, 365 days, expiry from day 366 |
| Notifications | Staging owner | Mailbox independent of the primary account |
| Destructive tests | Disposable staging targets | Never against real production data |

Each plan schedules a backup every 12 hours. The Osaka backup vault enforces 14 days of retention. The Tokyo PITR log setting is seven days. Bucket retention cannot be locked through the staging root. Review the 42-day journal window **before** any backup, clone or export is kept longer than 28 days. A recovery point older than the journal cannot be trusted.

Only the matching sign-in identity gets object creation on the ledger bucket. The target protocol writes the intent and confirmation directly under `security/` in Osaka. No transfer agent, transfer grant or operator-log bucket is required. The operator log stays in Tokyo and may be lost with its project. An attempted action is never proof of authorization. The database backup and the ledger are distinct sources of recovery evidence.

## Local checks

Run `just cloud-infra-check` at the repository root with OpenTofu 1.13, ShellCheck 0.12, uv and Python 3.11 or newer. It checks both application environments, both vault roots, the shared module, local workflow fixtures, bootstrap scripts and the deployment steps. Initialization disables the remote backend. The plans use mocked providers and the workflows consume local responses with a fixed clock. These tests cannot prove that Google accepts the workflow, that effective IAM grants match the plan or that a message arrives.

## Phase 1. Staging vault

Complete [steps 1.0 through 1.5](../staging-vault/README.md) using synthetic data. Prepare billing, state, channel and staging pipeline access **before** merging the infrastructure. The pipeline looks up the channel before applying anything. Keep staging and production state separate. A missing channel must fail planning with the default monitoring setting. A repeat plan using the channel must report no changes.

## Backup association and fallback

The vault module leaves association to the owner so the vault remains operable without its source. Follow Google's [enhanced backup procedure](https://docs.cloud.google.com/sql/docs/postgres/backup-recovery/manage-enhanced-backups) and [Backup and DR access requirements](https://docs.cloud.google.com/backup-disaster-recovery/docs/cloud-console/sql/csql-backup). Record every operation in a private change record.

1. Confirm the actual instance version, tier, region, organization constraints and plan eligibility. Test conversion **and reversal** first on a disposable instance matching production. Capture a standard backup and prove it restorable. Record the old and new restore windows, deletion protection and recovery points. Pause releases during the change. Stop if coverage cannot be preserved.
2. Obtain `backup_vault_agent` and `backup_plan` from the corresponding vault root outputs. On the source project enable Backup and DR and grant only that managed agent `roles/backupdr.cloudSqlOperator`. Verify any organization restriction. Never broaden an allowlist to the whole vault project.
3. With temporary association rights in the source and access to the selected plan, associate the source's `projects/<source>/instances/main` with that plan in `asia-northeast1`. Check the plan points to `inferno-main` in `asia-northeast2`. Verify the enhanced tier, earliest and latest recoverable times, first full and incremental backups and clean subsequent platform plan. Remove temporary human rights.
4. If conversion fails, stop releases. With owner approval follow the rehearsed reversal, restore standard backup and PITR settings, take and verify a new backup and measure any gap. Preserve previous recovery points and deletion protection. Never use an old writer revision to work around a vault incident. If coverage cannot be proved, keep restored access closed.

## Phase 2. Production vault

Use the dormant account under a separate browser profile and credential configuration, with two physical security keys, independent recovery methods and separate billing and payment. Use a hierarchy outside the daily administrator's control. Verify the active account, application-default credentials, project ancestry, effective IAM, groups, impersonation paths, organization restrictions and ability to detach billing or remove liens. A policy you cannot inspect remains unverified.

1. **2.1 Setup.** Create the production vault project and enable the bootstrap APIs listed for staging. Create the private versioned state bucket in Osaka with uniform access and public access prevention. Never run the application bootstrap in this project. No workflow, CI identity or daily login gets production vault administration. Verify that both the budget and Monitoring channel reach an inbox that survives suspension of the primary Google account. Test with the primary login signed out. Store the channel resource name privately. Do not store the address in the repository.
2. **2.2 Cross-project grant.** Apply the source grant above. If domain-restricted sharing blocks it, stop for an owner-reviewed exception limited to this one principal. Record the result.
3. **2.3 Protection.** Complete the association procedure. Confirm both backup types, 14-day minimum, active Tokyo PITR and deletion protection. The independent backup incident must close. The overdue rehearsal incident is expected until phase 5.
4. **2.4 Independence.** With the daily login and Tokyo source unavailable to the operator, use only the dormant account to restore a full backup into a new isolated Osaka instance. Measure elapsed time, loss and cost. Verify synthetic markers and remove the instance.
5. **2.5 Separation.** Use [effective permission checks](https://docs.cloud.google.com/policy-intelligence/docs/troubleshoot-access) for the daily login, source identities, pipeline, inherited roles and billing access. No destructive path to vault objects, backup, state, lien, billing or monitoring may remain. As production sign-in create one unique test object under `probe/`. Never put a test object under `security/` in production. Confirm denial of read, replace and delete rights without mutating real objects.
6. **2.6 Notice.** With owner approval withdraw the agent grant for a single scheduled backup while the rehearsal incident is open. Verify backup mail at the independent mailbox within a day. Restore the grant even on failure, check the next backup and verify incident closure. Repeat with the dormant administrator signed out.
7. **2.7 Cost.** After seven days separate initial full transfer, recurring incremental storage, management, transfer, monitoring, retention and restore compute for both vaults. Compare projected production cost with $1–2/month and total idle cost with the roughly $40/month programme target. Require owner acceptance of staging cost. Resolve overruns without lowering protection. Store evidence under `setup/` in the rehearsal bucket. Record C1 and C2 only when proved. Lock nothing here.

### Owner setup for 2.1

Only the dormant administrator runs this procedure after phase 1. On a new project create the state bucket once. For any pre-existing state, stop and review resource addresses and retention before planning. Never approve an unexpected replacement.

```bash
gcloud storage buckets create gs://inferno-racing-vault-tofu-state \
  --project=inferno-racing-vault --location=asia-northeast2 \
  --uniform-bucket-level-access --public-access-prevention
gcloud storage buckets update gs://inferno-racing-vault-tofu-state --versioning
```

Set `TF_VAR_notification_channel` to the verified resource name in the form `projects/inferno-racing-vault/notificationChannels/<digits>`. Keep the saved plan in a restricted directory outside the checkout. Review the plan before applying it.

```bash
cd infra/envs/vault
tofu init -input=false -lockfile=readonly
tofu plan -input=false -out="${PRIVATE_DIR:?}/vault.tfplan"
# After owner review of this exact plan
tofu apply "$PRIVATE_DIR/vault.tfplan"
tofu plan -input=false -detailed-exitcode
tofu output -raw backup_vault_agent
tofu output -raw backup_plan
```

Require repeat exit code zero and the independent project lien. Verify the first backup incident reaches the separate mailbox while the instance is still unassociated. A missing channel must block the default plan. The explicit `enable_monitoring = false` setting removes monitoring and is never the remedy for channel lookup failures.

## Monitoring response

The half-hourly `vault-health` workflow reads the vault's [data sources](https://docs.cloud.google.com/backup-disaster-recovery/docs/reference/rest/v1/projects.locations.backupVaults.dataSources). A missing or ambiguous active source, an incomplete listing, unsuccessful latest backup, or a future or at least 20-hour-old consistency point fails the check. Inspect the last good backup, source association, failed jobs, permissions and schedule immediately. The [alert strategy](https://docs.cloud.google.com/monitoring/api/ref_v3/rest/v3/projects.alertPolicies) requests a daily repeat while open. A separate policy detects 90 minutes without a completed execution. For absence, inspect the scheduler, invoker and execution history even if the last backup looked healthy.

In production `vault-rehearsal` runs under a separate identity with its own failure and absence policies. Review the newest report and rerun an incomplete drill. Setup evidence cannot satisfy this check. Inspect failed or skipped managed restore verification and confirm cleanup if that optional service is enabled. Managed verification alone cannot prove safe authorization after replay.

## Phase 3. Applications

Only after phases 1 and 2 pass, rework the policy, capture, writer and offline replay changes in that order. The [application acceptance matrix](https://github.com/m3rlin45/motorsports_data_notebook/pull/923#issuecomment-7940088916) governs the local tests. Run `just cloud-test`, `just cloud-recovery-e2e` and `just cloud-infra-check` at the resulting revision. Complete the [later staging drill](../staging-vault/README.md#later-staging-drill-after-both-vaults-pass). Do not enable recovered device traffic until the revoked-credential regression passes.

## Phase 4. First protected release

Hold publication until staging has marked the exact commit and production drain failure and absence alerts have been attached and tested. Ship migration 0018 and the writer in the same production release with the Osaka ledger configured from the first row. Run the drain after rollout to cover writes by the previous revision and require zero pending operations. Remove a test passkey on the owner's account and verify its matching pair under the dormant identity. Fix forward on problems. A rollback suspending intent-before-commit requires an explicit owner exception.

## Phase 5. Rehearsals

Quarterly, and before the first lock, run both drills in isolation with no public routes, mail or scheduled jobs. Keep production online. For each drill revoke a test membership and passkey after the selected point. Prove both fail on the restored copy, an untouched owner can sign in afresh and cross-team access stays denied. Read and explain every uncertain intent before declaring success.

| Drill | Procedure | Maximum loss | Time to reopen |
|---|---|---|---|
| Tokyo corruption | Freeze a primary clone, restore an earlier PITR clone, run live-source replay between them without vault input | 5 minutes | 2 hours |
| Loss of Tokyo or the source project | Restore an Osaka vault backup with only the dormant identity, inventory the journal and run source-loss replay without source access | 24 hours | 24 hours |

Record the selected consistency point, incident and safe-service times, measured loss, additional rollback, access and isolation results, exclusions, uncertain attempts, costs and cleanup for each. Verify deletion of clones and temporary compute. Upload **one** private report covering both drills under `gs://inferno-racing-vault-rehearsals/reports/` with a unique UTC timestamp and create-only precondition. Use suffix `-ok.json` only when everything passed, otherwise `-failed.json`. Missing, failed or over-100-day-old reports must alert. Rehearse again on staging after recovery tool changes.

## Phase 6. Lock and readiness

After passing both drills obtain separate explicit owner decisions before setting `backup_lock_time` for the 14-day vault or `lock_object_retention` for **both** the 42-day ledger and 365-day report bucket. These locks are irreversible. Keep approved values in all subsequent private plans. Verify effective retention and record readiness on #435 before any outside invitation. Keep the backup, absence, rehearsal and production drain alerts attached.
