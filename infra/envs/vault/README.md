# Production recovery vault (#435)

This root is applied by the dormant vault administrator. It has its own Google Cloud
project, payment method and state bucket. It uses the Osaka region (`asia-northeast2`)
for storage and health checks, and the Tokyo region (`asia-northeast1`) for the plan
attached to Cloud SQL `main`. No staging resources are included. The root creates no
standing database, VM, service or pipeline.

The owner must still verify independence, service compatibility, live restore results,
cost and alert delivery, then authorize irreversible retention locking and decide whether
recovery is ready before inviting outsiders. The offline/GCP-loss recovery is #914.

## Resources and authority

| Resource | Protection and access |
|---|---|
| Backup vault `inferno-main` | 14 days of minimum enforced retention, protected by a project lien. Plan `production-main` takes incremental backups every 12 hours after the initial full backup. Tokyo PITR logs are kept 7 days. |
| `inferno-racing-vault-ledger` | 365-day retention, lifecycle expiry after 366 days |
| `inferno-racing-vault-operator-log` | 180-day retention, lifecycle expiry after 181 days |
| `inferno-racing-vault-rehearsals` | Owner's rehearsal evidence, 365-day retention |
| `vault-health` | Osaka Workflows check, every half hour through Cloud Scheduler, with alerts in this project |

The two copies accept direct object creation from production `signin` only. They also have
hourly Storage Transfer Service pulls under the vault project's own service agent with
no source or destination deletion and no overwrites. The source and vault object names
must agree. Existing operator records are captured by the initial pull, and subsequent
pulls copy missing objects. Retention in each vault bucket begins when an object arrives.

Storage Transfer Service is asynchronous, and can skip an existing name. Compare source
and vault object names and hashes when checking replication. A successful pull cannot
prove that the original database completed every security mutation or that an absent
object was never written. Restore still needs independent ledger coverage and replay.

The vault health account can read backup and transfer status and rehearsal reports. The
scheduler account can start the workflow. Neither is granted production access. The
primary project's pipeline and owner get no vault administration, state, impersonation,
restore or billing rights. If the everyday login needs status access, grant it only
`roles/monitoring.viewer` in the vault project and check inherited permissions first.

The Backup and DR access restriction allows independent organizations for backup and
recovery. Actual access still requires IAM. This setting is chosen at vault creation.
Cloud SQL uses Google-managed encryption, so no Tokyo-only CMEK is necessary for a full
Osaka restore. See [vault location compatibility and retention](https://docs.cloud.google.com/backup-disaster-recovery/docs/concepts/backup-vault).

## 1. Establish the independent account and project

The owner must create the dormant account with its own two physical security keys,
independent recovery methods and a separate billing account and payment method. Neither
account is a recovery route for the other. Keep the vault project outside any organization
or folder administered by the daily login. Check inherited Organization policies,
including domain restricted sharing, before choosing the hierarchy. Do not weaken the
separation to make any cross-project grant work.

Use a separate browser profile and separate `CLOUDSDK_CONFIG` on the owner's machine.
Sign in to `gcloud` and application-default credentials specifically as the dormant
account, without a service-account key. Verify both accounts before any apply. Create
`inferno-racing-vault`, link its independent billing account and enable Service Usage,
IAM, Cloud Resource Manager and Cloud Storage. Use the following state bucket once, with
versioning and private IAM access. Its location and access are independent of the
production project's state bucket.

```bash
gcloud storage buckets create gs://inferno-racing-vault-tofu-state \
  --project=inferno-racing-vault --location=asia-northeast2 \
  --uniform-bucket-level-access --public-access-prevention
gcloud storage buckets update gs://inferno-racing-vault-tofu-state --versioning
```

Review the current identity, project ancestry, effective project and bucket policies,
service account policies, organization/folder IAM and billing-account IAM. Use the
[Policy Troubleshooter](https://docs.cloud.google.com/policy-intelligence/docs/troubleshoot-access)
for inherited or conditional access. Include groups, delegated administrator rights,
service account impersonation, recovery accounts, billing association changes and
project lien removal. An unreadable policy is an unresolved check. Confirm the daily
login cannot grant itself roles, unlink vault billing, disable APIs or alter alerting.

Apply the first plan from a reviewed revision, with all variables at their defaults.
Keep the state and plan in this account; they are private. No CI or release uses this root.

```bash
cd infra/envs/vault
tofu init -input=false -lockfile=readonly
tofu plan -out=initial.tfplan
tofu apply initial.tfplan
tofu output -raw backup_vault_agent
tofu output -raw transfer_agent
```

The last two outputs identify the managed agents. Keep their full principal names out of
public logs. The vault has a project lien independent of the additional lien Google
creates for protected backups. Verify both after the first backup. Set a budget alert on
the vault billing account for its approved $1–2/month target and receive the alert at an
address independent of the primary account. Budget alerts do not stop services.

## 2. Establish the production-to-vault grants

Under the production owner's login, use the vault agent from the output above (prefix
`serviceAccount:` if the output is a bare email). Enable the Backup and DR API and grant
that agent `roles/backupdr.cloudSqlOperator` in **production**. Give the transfer agent
(the complete IAM member from `tofu output -raw transfer_agent`) two read-only roles on
each **production** bucket. These are bootstrap-managed grants, like other owner-managed
bootstrap exceptions, and production's member-by-member IAM apply preserves them.

```bash
gcloud services enable backupdr.googleapis.com --project=inferno-racing-prod
gcloud projects add-iam-policy-binding inferno-racing-prod \
  --member="$VAULT_BACKUP_MEMBER" --role=roles/backupdr.cloudSqlOperator
for kind in ledger operator-log; do
  for role in roles/storage.legacyBucketReader roles/storage.objectViewer; do
    gcloud storage buckets add-iam-policy-binding "gs://inferno-racing-prod-$kind" \
      --member="$VAULT_TRANSFER_MEMBER" --role="$role"
  done
done
```

Inspect the [Backup and DR Cloud SQL role requirements](https://docs.cloud.google.com/backup-disaster-recovery/docs/cloud-console/sql/csql-backup)
and [transfer source and destination roles](https://docs.cloud.google.com/storage-transfer/docs/source-cloud-storage).
The pull service agent must have effective bucket metadata and list/get permissions in
production, and create/list/get in Osaka. Verify it lacks object deletion and overwrite
permissions at the destination, including inherited and default service agent roles.
Production `signin` should have only create permission at the two vault buckets. An object
creator cannot replace an existing object because replacement also requires delete.

In disposable projects and buckets with equivalent restrictions, test both principals and
the everyday login with the API and console. Create a dummy object, then attempt to replace
it, delete it, change its retention, delete its bucket, delete/alter a backup, remove the
project lien, change billing and stop the vault monitor. Verify the allowed append and
read operations separately. Stop a source-side copy grant or backup schedule and verify
that the independent vault raises an incident. Perform the same checks with the dormant
administrator signed out. Production can stop future source backups or writes, so the
independent status check must still detect that loss of protection. Never run destructive
probes against actual production objects.

## 3. Database migration and fallback

Cloud SQL enhanced and standard backup tiers are mutually exclusive. Google documents
cross-project and cross-region enhanced backup support, including recovery after the
source project is deleted. The exact PostgreSQL 18 `ENTERPRISE` `db-f1-micro` migration,
retained standard backups and usable PITR window must still be demonstrated on Google
Cloud. Do this first on a disposable instance of the same version and tier, using a
separate rehearsal vault and plan, and synthetic data with known timestamps. Test both
conversion and rollback. See [backup options](https://docs.cloud.google.com/sql/docs/postgres/backup-recovery/backup-options)
and [manage enhanced backups](https://docs.cloud.google.com/sql/docs/postgres/backup-recovery/manage-enhanced-backups).

Before the production switch, inventory current standard backup IDs, recovery points,
retention and latest/earliest PITR times. Take an on-demand standard backup, prove it
restorable and retain it through the cutover. Keep backup and database deletion
protection enabled. Record the cutover time, check PITR and backup coverage on both sides
of it and pause releases during the change, which may restart the instance. If the
standard backup cannot be retained or restored through conversion in the disposable test,
stop before production conversion and review the migration with the owner.

The plan association is a workload-project object. The dormant administrator attaches it
once under temporary production rights, so vault state can still be planned without the
production project. Grant only the Cloud SQL and Backup and DR association permissions
needed for this operation in production, or temporarily `roles/cloudsql.admin` and
`roles/backupdr.backupUser` there. The daily identity gets no vault role from this operation.
Under the dormant account, run:

```bash
gcloud backup-dr backup-plan-associations create production-main \
  --project=inferno-racing-prod --workload-project=inferno-racing-prod --location=asia-northeast1 \
  --resource=projects/inferno-racing-prod/instances/main \
  --resource-type=sqladmin.googleapis.com/Instance \
  --backup-plan=projects/inferno-racing-vault/locations/asia-northeast1/backupPlans/production-main
gcloud backup-dr backup-plan-associations trigger-backup production-main \
  --project=inferno-racing-prod --location=asia-northeast1 --backup-rule-id=twice-daily
```

Verify the association, backup tier `ENHANCED`, completed first backup, consistency time,
14-day enforced retention, deletion protection, and seven-day PITR setting. Confirm the
latest recoverable Tokyo time meets the five-minute objective. The backup plan uses a
12-hour interval to leave margin for the 24-hour loss allowance even if backup duration
varies. Measure the actual intervals and first and incremental transfer sizes. Remove the
temporary human production grant after verification.

The normal production OpenTofu declaration still contains the standard backup settings
as fallback. In provider 8.12, backup-tier is computed and
[the SQL provider suppresses standard backup-setting changes when the API reports ENHANCED](https://github.com/hashicorp/terraform-provider-google/blob/v8.12.0/google/services/sql/resource_sql_database_instance.go#L3271-L3285).
Prove a clean production `settled` plan after switching, and an ordinary instance settings
update in the disposable test. If that combination attempts to change backup settings,
repair the provider configuration before continuing. The separate vault monitor detects
an absent association even though the provider suppresses these setting diffs.

If the enhanced backup does not complete or PITR cannot meet the approved target, maintain
the outside-invitation hold. With the owner and temporary production rights, remove the
association (`gcloud backup-dr backup-plan-associations delete production-main
--project=inferno-racing-prod --location=asia-northeast1`), restore the standard tier and
verify standard backup and PITR settings against the platform declaration. This operation
retains existing vault backups until their expiry. Trigger and prove a new standard backup;
check the gap before resuming normal operations. Keep the earlier standard backup and
retained enhanced backups until replacements have been restored and their retention
obligations satisfied. Age out the temporary standard on-demand backup deliberately,
within the ledger's retention coverage. Retest further migrations before trying again.

## 4. Seed copies and activate independent monitoring

After the grants and database association, create a verified email notification channel
by hand in the vault's Cloud Monitoring console. Set `enable_transfers = true` and
`notification_channel` to its full resource name (`projects/inferno-racing-vault/
notificationChannels/CHANNEL_ID`, on one line) in a private vault tfvars file. The root
requires a vault channel to activate the policies, and owns the attachment and enabled
state. Only the channel resource ID is in the settings and state. The recipient's address
stays in Monitoring. Review the plan and apply it under the independent login. Keep those
settings for later applies. The schedule's configured start date may already be in the
past, in which case the service starts the recurring job the following day. Run each new
transfer job once from the Storage Transfer Service console to seed it immediately and
confirm that the scheduled hourly moves continue. Before direct
vault recording is activated in production, compare the inventories and checksums of
existing ledger and operator-log objects. Check the creation-to-copy lag and transport
failures when records are actively written, and check again after sign-out. Verify both
source and vault buckets independently of the database. No transfer or backup success
can establish complete security history by itself.

For inventory verification, create a fresh private directory outside the checkout, and
set `RECOVERY_DIR` to it. Use `set -o pipefail` for the listing commands. In separate authenticated sessions, export the production and
vault listings using the respective account. Capture the production list first. For
example, under production, then under the dormant account:

```bash
umask 077
for kind in ledger operator-log; do
  gcloud storage objects list "gs://inferno-racing-prod-$kind/**" --raw \
    --format='csv[no-heading](name,size,md5Hash,crc32c)' | LC_ALL=C sort > "$RECOVERY_DIR/prod-$kind.csv"
done
# Switch to the independent account/configuration before the following loop.
for kind in ledger operator-log; do
  gcloud storage objects list "gs://inferno-racing-vault-$kind/**" --raw \
    --format='csv[no-heading](name,size,md5Hash,crc32c)' | LC_ALL=C sort > "$RECOVERY_DIR/vault-$kind.csv"
  LC_ALL=C comm -23 "$RECOVERY_DIR/prod-$kind.csv" "$RECOVERY_DIR/vault-$kind.csv"
done
```

An empty comparison for each bucket means every listed production object has its matching
vault metadata. Treat command failures, missing hashes, names or mismatches as failed
verification. For a suspect object, independently read and compare its bytes and SHA-256.
Keep inventory files private and remove them after recording the results. Vault copies may
outlive source copies. Record the source object creation time and matching vault creation
time of new entries to measure the copy delay.

Set `VAULT_CHANNEL` to that channel resource name. Use the following status-only commands under the dormant account and confirm the
channel is enabled and verified, and all three policies are enabled with that channel attached.
Check that only the independent project controls the policies and channel.

```bash
gcloud beta monitoring channels describe "$VAULT_CHANNEL" --project=inferno-racing-vault \
  --format='value(type,enabled,verificationStatus)'
gcloud beta monitoring policies list --project=inferno-racing-vault \
  --format='table(displayName,enabled,notificationChannels)'
```

A missing or unverified recipient is a failed readiness check, even if the Terraform plan
is clean. Complete the actual mail delivery test under the independent account.

`vault-health` runs at :15 and :45 UTC. It reads backup state and consistency time from
the vault, calls the independent transfer job APIs, and reads rehearsal-report object
metadata. It fails on a failed last database backup, a missing association, an age of 20
hours or more, a disabled or failed transfer, no successful transfer started within two
hours, failed transfer counters, or a failed/missing/old rehearsal report. Monitoring
alerts on failed executions and on no completed executions for 90 minutes. Inspect the
failed execution privately to locate the first failed check. A channel must be attached
and the actual failure and absence alerts proved with disposable resources, including
a schedule stopped before its first successful run. Run an initial check manually with
`gcloud workflows run vault-health --location=asia-northeast2 --project=inferno-racing-vault`.
A status check cannot verify whether a backup actually restores or guarantee replication
completeness; the rehearsal measures those separately.

## 5. Recovery rehearsals and recorded results

Use a disposable recovery project under the independent account, with the Cloud SQL and
Backup and DR APIs enabled. Keep Firebase, public services, job scheduling, production
service identities and mail sending disconnected. Recreate identities and the required
configuration only inside the isolated project. Follow the
[offline replay and recovery procedure](../../../cloud/Recovery/README.md) and keep its
access gate closed until all security coverage checks succeed. Export the independent
ledger and operator log under the dormant account into a new empty private directory on
the isolated recovery machine. Keep the originals intact.

```bash
umask 077
mkdir -p "$RECOVERY_DIR/ledger" "$RECOVERY_DIR/operator-log"
gcloud storage rsync --recursive --checksums-only \
  gs://inferno-racing-vault-ledger "$RECOVERY_DIR/ledger"
gcloud storage rsync --recursive --checksums-only \
  gs://inferno-racing-vault-operator-log "$RECOVERY_DIR/operator-log"
```

Check all copy exit statuses and inventory coverage before replay. Keep the temporary
export restricted and remove it after the drill. Use that export only for the isolated recovery.

The approved measurements are:

| Incident | Recovery point age | Time to safe service |
|---|---:|---:|
| Accidental corruption, Tokyo PITR | 5 minutes | 2 hours |
| Primary project or account lost, backup | 24 hours | 24 hours |
| Tokyo unavailable, backup | 24 hours | 24 hours |

1. For PITR, identify the backup and desired pre-corruption time. Use the [PITR procedure](https://docs.cloud.google.com/sql/docs/postgres/backup-recovery/pitr)
   to create a new isolated Tokyo instance. Record the usable recovery point and additional
   loss from selecting the instant before corruption. Cross-region backup PITR still requires
   the original region.
2. Sign out of the everyday account and remove the recovery operator's temporary production
   access. Using the dormant account alone, list the vault data sources and backups, then
   select a completed backup by consistency time. For this drill, use a disposable source
   project that has actually been removed or made unavailable. Restore to a new isolated
   project in Tokyo. Never delete the real production project as a rehearsal.
3. Restore the full backup to a new Osaka instance, with no source-project or Tokyo database
   access. For both full restores use the vault's backup resource path (see
   [full Cloud SQL restore](https://docs.cloud.google.com/backup-disaster-recovery/docs/cloud-console/sql/csql-restore))
   and target project, region and a fresh instance name. For example, list the vault's data
   sources with `gcloud backup-dr data-sources list --project=inferno-racing-vault
   --location=asia-northeast2 --backup-vault=inferno-main`; list its backups with
   `gcloud backup-dr backups list --project=inferno-racing-vault --location=asia-northeast2
   --backup-vault=inferno-main --data-source=DATA_SOURCE`. Select Restore from the vault
   backup's details. Explicitly choose the isolated target project, name and region. Check
   connector enforcement, no authorized networks, no restored live login grants and no
   production traffic before proceeding.
4. Repeat the two-team removal and credential/ownership tests, ledger replay, incomplete
   coverage refusal and operator history checks required by #435 C3. Include independent
   copies and verify that no security mutation or record has been lost beyond the allowed
   outcome. Measure time until safe service, even when ordinary database recovery finished
   sooner. Record failure if safe service could not be opened within the objective.
5. Delete only the temporary recovery compute after the checks, including isolated clones,
   jobs and their permissions. Confirm there are no retained billable rehearsal resources
   except expected reports and protected test backups. Record costs and cleanup.

Schedule a monthly isolated rehearsal for the first day of each month.
[Automated restore verification](https://docs.cloud.google.com/backup-disaster-recovery/docs/restore-data/automated-restore-verification)
for Cloud SQL currently requires an allowlisted project and CLI setup outside OpenTofu.
Request approval for the vault project through Cloud Customer Care or the technical account
manager, giving its ID and number privately. Use CLI 593 or later. Keep the orchestration
and template in the vault project and use a dedicated isolated recovery target project.
Enable Backup and DR and Cloud SQL APIs on the target project. The monthly automated
restore also needs the project-level Backup and DR service agent (distinct from the agent
for an individual vault). Let `VAULT_AGENT` be the IAM member
`serviceAccount:service-VAULT_PROJECT_NUMBER@gcp-sa-backupdr.iam.gserviceaccount.com`.
Under the independent login grant that member `roles/cloudsql.admin` **in the isolated
target project only**. The production owner grants it `roles/cloudsql.viewer` on production
for this automated check, as required by Google. Keep the vault independent of those
source permissions and exercise the separate source-loss drill without them.

```bash
gcloud projects add-iam-policy-binding "$RESTORE_PROJECT" \
  --member="$VAULT_AGENT" --role=roles/cloudsql.admin
# Under the production owner, in a separate authenticated session:
gcloud projects add-iam-policy-binding inferno-racing-prod \
  --member="$VAULT_AGENT" --role=roles/cloudsql.viewer
```

In the dormant account's session, set `RESTORE_PROJECT` to the isolated project's ID and
`DATA_SOURCE` to production main's source ID in the Osaka vault. Configure the template
and plan below after testing equivalent settings with a disposable source. The isolated
instance keeps the source database version and tier, requires the connector and has no
network authorization or production application connections. The automatic cleanup needs
deletion protection disabled on this disposable target. Check those settings on the first
test instance and verify that its temporary backups or logs do not survive cleanup.

```bash
properties=$(jq -nc --arg project "$RESTORE_PROJECT" '{
  project: $project,
  instance: "test-restore-{EXECUTION_ID}",
  body: {restoreInstanceSettings: {
    region: "asia-northeast2",
    settings: {tier: "db-f1-micro", edition: "ENTERPRISE",
      connectorEnforcement: "REQUIRED", deletionProtectionEnabled: false,
      retainBackupsOnDelete: false,
      backupConfiguration: {enabled: false, pointInTimeRecoveryEnabled: false},
      ipConfiguration: {ipv4Enabled: true, authorizedNetworks: [], sslMode: "ENCRYPTED_ONLY"}}
  }}
}')
gcloud backup-dr restore-templates create production-main \
  --project=inferno-racing-vault --location=asia-northeast2 \
  --resource-type=sqladmin.googleapis.com/Instance \
  --data-source="projects/inferno-racing-vault/locations/asia-northeast2/backupVaults/inferno-main/dataSources/$DATA_SOURCE" \
  --restore-properties="$properties"
gcloud backup-dr restore-verification-plans create monthly-osaka \
  --project=inferno-racing-vault --location=asia-northeast2 \
  --schedule='0 1 1 * *' --time-zone=Asia/Tokyo \
  --success-cleanup-delay=1h --failure-cleanup-delay=24h
gcloud backup-dr restore-verification-plan-associations create production-main \
  --project=inferno-racing-vault --location=asia-northeast2 \
  --restore-verification-plan=monthly-osaka \
  --resource-type=sqladmin.googleapis.com/Instance \
  --restore-template=projects/inferno-racing-vault/locations/asia-northeast2/restoreTemplates/production-main
gcloud backup-dr restore-verification-plan-associations trigger-restore-verification production-main \
  --project=inferno-racing-vault --location=asia-northeast2 --restore-verification-plan=monthly-osaka
```

Inspect status, restore elapsed time and cleanup in Backup and DR's Jobs or Reports view.
The independent **Vault automated restore verification failed** alert watches its job
logs for failure or skip status. Prove the alert using a disposable failed execution,
including cleanup failure. If a verification resource remains, use its execution ID
from the report to retry cleanup, then verify the isolated project's instance list.

```bash
gcloud backup-dr restore-template-executions trigger-restore-cleanup "$EXECUTION_ID" \
  --project=inferno-racing-vault --location=asia-northeast2 --restore-template=production-main
gcloud sql instances list --project="$RESTORE_PROJECT"
```

Trigger tests through the plan association to get automatic cleanup. If production source
access is lost, perform the independent full backup restore manually, since the managed
verification may need source backup-run metadata. Managed instance restore verification
alone cannot verify replay or current authorization. Until the allowlisted service is
available and validated, the owner must perform the monthly drill manually. Continue the
monthly full replay checks even if automated restore verification is available. The monitor
independently alerts when the most recent complete rehearsal report is older than 35 days
or recorded as failed.

Write a private JSON report per drill to `gs://inferno-racing-vault-rehearsals/`, with a
unique UTC timestamp and suffix `-ok.json` only if the complete drill passed, or
`-failed.json` otherwise. Record the tested scenario, source and restore region, source
backup/consistency time, observed data loss, extra rollback loss, start and safe service
times, isolation and replay results, alert delivery, cleanup and costs. The report marker
is for scheduling and health only. Follow the replay procedure to authorize reopening.
Use a new report name per completion; for a passing drill the upload is:

```bash
gcloud storage cp "$RECOVERY_DIR/report.json" \
  "gs://inferno-racing-vault-rehearsals/$(date -u +%Y%m%dT%H%M%SZ)-ok.json" \
  --if-generation-match=0
```

Use `-failed.json` for all incomplete or failed drills. Include the three scenarios in
one monthly report, with these fields for each: `scenario`, `backup_consistency_time`,
`incident_time`, `restored_to_time`, `safe_service_time`, `data_loss_minutes`,
`additional_rollback_loss_minutes`, `elapsed_minutes`, `checks`, `cleanup`, `cost_usd`.
Record each failed or unavailable check explicitly. A complete report also records the
date, outcome and alert delivery. Publish only sanitized results and the owner's
readiness decision on #435.

## 6. Lock retention after rehearsals and owner approval

After the independent restore and deletion tests meet the recovery targets, review a
plan with `backup_lock_time` set to the approved future UTC instant (RFC3339), and
`lock_object_retention = true` in the private vault settings file. After the effective
instant the database vault's minimum retention can only increase. GCS locks apply
immediately and are likewise irreversible. Verify the locks from both API and console,
confirm the retained periods and project liens, and repeat the negative access tests
with the daily account on equivalent disposable resources. Keep the selected values for
later plans. Check a clean second plan and ongoing alerts. Sign out of the dormant
browser profile and revoke its CLI and application-default login sessions in its isolated
configuration. Managed backups and monitoring must continue without that login.

## 7. Cost and acceptance

The [Backup and DR pricing table](https://cloud.google.com/backup-disaster-recovery/pricing)
lists $0.052/GiB-month for Osaka standard vault storage, $0.072/GiB-month for stored Cloud
SQL backup management for Tokyo and $0.08/GiB for Asia-to-Asia cross-region transfer.
For illustration, 10 GiB average stored and 1 GiB incremental transfer monthly gives
$1.32/month before the transaction logs, GCS copies, replication, monitoring and drills.
The assumed 10 GiB first full transfer adds $0.80 once. Average stored backup bytes can
exceed the current database footprint and these are hypotheses, not measurements.

Record the initial transfer separately. Compare the actual recurring vault bill to the
$1–2 target and the total idle bill including staging to the roughly $40 programme target
(#469). In the example, $38.68 remains for the other services, before the additional vault
costs. #469 has no measured bill yet. Include restored instance time and disk allocation,
transfer out of the vault, logs, storage, management, Scheduler, Workflows and Monitoring
in the record. Review any overrun with the owner without shortening retention or relaxing
recovery objectives.

Local checks use `tofu init -backend=false -lockfile=readonly`, `tofu validate`, and
`tofu test` in this folder. CI runs those with mocked providers. They have no vault identity.
They verify resource declarations and the two plan positions, but cannot establish the
live API behavior, actual separation, cross-region restore, measured RPO/RTO, alert mail,
backup and copy costs or locking. Those evidence items remain open on #435 until the
owner completes the rehearsals and makes the readiness decision.
