# Production recovery vault (#435)

This root is applied by the dormant vault administrator. It has its own Google Cloud
project, payment method and state bucket. It uses the Osaka region (`asia-northeast2`)
for storage and health checks, and the Tokyo region (`asia-northeast1`) for the plan
attached to Cloud SQL `main`. No staging resources are included. The root creates no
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

The same command checks the monitoring workflow, failure and absence alerts,
and owner alert setup. Run [the local application rehearsal](../../../cloud/Recovery/README.md#local-rehearsal)
with `just cloud-recovery-e2e` before the [live rehearsals](#6-recovery-rehearsals-and-recorded-results).

## Resources and authority

| Resource | Protection and access |
|---|---|
| Backup vault `inferno-main` | 14 days of minimum enforced retention, protected by a project lien. Plan `production-main` takes incremental backups every 12 hours after the initial full backup. Tokyo PITR logs are kept 7 days. |
| `inferno-racing-vault-ledger` | 365-day retention, lifecycle expiry after 366 days |
| `inferno-racing-vault-operator-log` | 180-day retention, lifecycle expiry after 181 days |
| `inferno-racing-vault-rehearsals` | Owner's rehearsal evidence, 365-day retention |
| `vault-health` | Osaka Workflows check, every half hour through Cloud Scheduler, with alerts in this project |

The two copies grant object creation to production `signin`. The protected ledger
namespace in Osaka is `security/<operationId>/`. Each ledgered security change has a
complete version 2 JSON intent at `intent-<attempt UUID>.json` before PostgreSQL can
commit, and an identical payload at `committed-<attempt UUID>.json` after commitment.
Both identify the operation and its events. Retries use fresh create-only object names
and the recovery tool reconciles them by operation ID and payload. A Tokyo mirror under
`source/` records committed history for local diagnostics.

The hourly Storage Transfer Service pulls are vault-owned, disallow overwrites and both
kinds of deletion. The ledger pull places all Tokyo objects under Osaka `archive/`,
including older Tokyo objects named `security/…`. Operator-log entries retain their
original names. A primary object can never reach the protected protocol namespace by
this transfer. The primary has no administration rights over the pull. Compare source and archive
inventory and hashes to measure the copy delay. Retention in each vault bucket starts
when its object arrives. See [Storage Transfer Service destination paths](https://docs.cloud.google.com/storage-transfer/docs/create-transfers#specifying-source-and-destination-paths).

Only direct independent intents and confirmations, reconciled with an authoritative
source or a verified protected cutover and complete independent inventory, establish
security-change coverage. The archive and transfer status are useful for investigation
and continuity checks. An operator-log entry records an attempt. Preserve the difference
between an attempted action and a committed security change.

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
Verify the ledger transfer's destination path is `archive/` and its source is the
Tokyo ledger bucket. On disposable resources, put a test object named like an Osaka
`security/` intent in the source and prove it arrives only below `archive/security/`.
Check that no transfer references the direct protected namespace. If previous tests
populated Osaka `security/` with legacy objects, preserve them. The recovery inventory
rejects legacy or unknown objects in the protected prefix. A clean independent bucket
and its reviewed configuration must be established before relying on the protocol.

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
check the gap before resuming normal operations. After the protected writer cutover,
this fallback concerns the database backup option only. Keep the security writer in
its protected configuration and stop traffic if safe recovery cannot be assured. Do
not switch back to a writer that can commit without a durable intent. Keep the earlier standard backup and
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
confirm that the scheduled hourly moves continue. Before direct vault recording is
activated, compare the inventories and checksums of existing Tokyo ledger and
operator-log objects with the vault's archive and operator-log objects. Verify the
copy delay and transport failures for newly created records, and verify the direct
protocol writes independently. Check again after the dormant administrator signs out.

For inventory verification, create a fresh private directory outside the checkout and
set `RECOVERY_DIR` to it. Use `set -o pipefail` for the listing commands. In separate
authenticated sessions, export the production and vault listings under their respective
accounts. Capture the source list first. For example, under production, then under the
dormant account:

```bash
umask 077
for kind in ledger operator-log; do
  gcloud storage objects list "gs://inferno-racing-prod-$kind/**" --raw \
    --format='json(name,size,md5Hash,crc32c)' | jq -cS '.[]' | LC_ALL=C sort > "$RECOVERY_DIR/prod-$kind.jsonl"
done
# Switch to the independent account/configuration before the following commands.
gcloud storage objects list 'gs://inferno-racing-vault-ledger/archive/**' --raw \
  --format='json(name,size,md5Hash,crc32c)' | jq -cS '.[] | .name |= ltrimstr("archive/")' | LC_ALL=C sort > "$RECOVERY_DIR/vault-ledger.jsonl"
gcloud storage objects list 'gs://inferno-racing-vault-operator-log/**' --raw \
  --format='json(name,size,md5Hash,crc32c)' | jq -cS '.[]' | LC_ALL=C sort > "$RECOVERY_DIR/vault-operator-log.jsonl"
for kind in ledger operator-log; do
  LC_ALL=C comm -23 "$RECOVERY_DIR/prod-$kind.jsonl" "$RECOVERY_DIR/vault-$kind.jsonl"
done
```

An empty comparison for each bucket means the listed production objects have matching
archive or operator-log metadata. Treat command failures, missing hashes or names and
mismatches as failed verification. For a suspect object independently read and compare
its bytes and SHA-256. Keep inventory files private and remove them after recording the
results. Vault copies may outlive source copies. Record the source object creation time
and matching archive creation time of new entries to measure copy delay. Establish
protocol coverage separately using the direct independent objects.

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
hours or more, a disabled or failed transfer, a transfer routed outside its expected
source and destination (especially the ledger archive), overwrite or delete settings,
no successful transfer started within two hours, failed transfer counters, or a
failed/missing/old rehearsal report. Monitoring
alerts on failed executions and on no completed executions for 90 minutes. Inspect the
failed execution privately to locate the first failed check. A channel must be attached
and the actual failure and absence alerts proved with disposable resources, including
a schedule stopped before its first successful run. Run an initial check manually with
`gcloud workflows run vault-health --location=asia-northeast2 --project=inferno-racing-vault`.
The status check observes backup and archive health. It has no primary database rights
and cannot classify an unmatched intent or infer which transaction committed.
Production also has the `security-ledger` job alerts for failed and stopped confirmation
retries. Attach and test its notifications with `infra/bootstrap/owner_alerts.sh make production`
and `check production`. Inspect incomplete-protection responses and command failures
in the restricted production logs, including intent refusals which rolled back and have
no committed row for the drain to find. The vault monitor's success establishes neither
independent intent acceptance nor acknowledgement of a particular security change.


## 5. Establish the protected cutover

Before inviting outsiders and with the owner controlling activation, deploy the reviewed
new writer and recovery implementation with the production protection switch off. This
collects local security events while vault setup is pending. Do not claim independent
protection for those changes. Keep the existing database backups and the recorded archive.

### Fence and switch every writer

1. Fence the production system. Stop user and master traffic on Hosting, Cloud Run's
   direct `run.app` addresses and revision tags. Pause the hourly jobs and confirmation
   drain, prevent all new manual/approved command starts, and drain or cancel every
   previously started execution. Prevent old clients, service revisions, service accounts
   and privileged recovery sessions from reconnecting to the database. Verify the fence
   with the actual endpoints and database sessions. Record its start and controls.
2. Enable `recovery_vault_enabled` in a reviewed production release. All security writers
   must use the protected protocol and the correct independent ledger bucket. The normal
   pipeline creates candidate revision URLs before moving traffic and updates command and
   scheduled job images later in the same run. A fence must cover the entire transition,
   including candidates, job definitions, old revisions, direct invocation and the
   database. Temporary ingress changes that the infrastructure step reapplies are not a
   sufficient fence. Allow the release's guard, migration and health checks under the
   operator's verified controls. If the fence cannot survive those steps, keep recovery
   readiness closed and arrange the reviewed release and fence before establishing the
   cutover. No traffic or outside invitations may rely on the protected epoch until this
   sequence and the independent proof below succeed.
3. Check the completed release and the actual deployed versions and environment settings.
   Every callable security-writing service and command, including `signin`, `operator-action`,
   `make-team`, `break-glass`, `support-person`, the ledger drain and any new writer, must
   run the reviewed image with the independent ledger configured. Remove old revision
   routes and tags, finish old executions and prevent invocation of an unprotected image.
   Privileged manual SQL or a restored copy that bypasses the protocol must remain fenced.
   If an unprotected writer could have run before the cutover, reconcile all its effects
   in the authoritative database before taking the baseline. Record proof of the final
   fence and of current revision images, job definitions, configurations and settled plan.

The following commands help establish and inspect the fence during the
owner's planned maintenance window. Use the production owner and the approved controls,
keep results private, and inspect actual statuses instead of assuming a command succeeded.

```bash
gcloud scheduler jobs pause jobs-hourly --project=inferno-racing-prod --location=asia-northeast1
gcloud scheduler jobs pause security-ledger-hourly --project=inferno-racing-prod --location=asia-northeast1
for service in signin master server; do
  gcloud run services describe "$service" --project=inferno-racing-prod --region=asia-northeast1 \
    --format='json(status.traffic,spec.template.spec.serviceAccountName)'
  gcloud run revisions list --service="$service" --project=inferno-racing-prod --region=asia-northeast1
done
gcloud run jobs list --project=inferno-racing-prod --region=asia-northeast1
```

For each job with database or bucket write rights, inspect its current image, command,
configured ledger and recent executions privately using `gcloud run jobs describe JOB`
and `gcloud run jobs executions list --job=JOB` in the same project and region. Stop
or drain running executions and prove that a previously issued command or old revision
URL cannot reach the database. Check the source connection's identity and active
sessions as in the [recovery procedure](../../../cloud/Recovery/README.md). Keep the
fence against new security mutations while permitting only the explicitly controlled
ledger job and recovery operator below.

### Drain and seal the baseline

Run the upgraded `security-ledger` full backfill against the authoritative frozen
source. It emits matching historical intent and confirmation pairs for each already
committed ledger operation, using the independent direct namespace. Reconcile existing
ledger rows and their payloads. Then drain any outstanding confirmation, wait for the
job to finish and revoke its permission to run again until the fence is lifted.
Complete the full backfill and normal no-argument drain with the security ledger job's
reviewed image and vault environment. Under the owner-approved fence:

```bash
gcloud run jobs execute security-ledger --project=inferno-racing-prod --region=asia-northeast1 \
  --args=signin/InfernoCloud.SignIn.dll,security-ledger,backfill --wait
gcloud run jobs execute security-ledger --project=inferno-racing-prod --region=asia-northeast1 \
  --args=signin/InfernoCloud.SignIn.dll,security-ledger --wait
```

Inspect execution success and reconcile the actual objects. The archive transfer checks
only copied source objects. Resolve every missing, inconsistent or unexpected pair
while the source is available.

Gather a fresh independent inventory of the full `security/` prefix from the dormant
account. Use the [offline recovery procedure](../../../cloud/Recovery/README.md) and its
`inventory` command. With `CUTOVER_ID` a unique operator-assigned identifier and
`FENCED_AT` the recorded UTC fence time, set the point ID and time to the cutover ID and
fence time for this baseline. The manifest records object names, generations, SHA-256,
the named vault bucket and point, and the inventory time. Keep the downloaded bytes
and manifest private. Use the authenticated Cloud SQL connector to the authoritative
source for the `cutover` command and record its verified project, region and instance.

```bash
# From the repository root in the restricted operator environment. Use a new directory.
export INFERNO_RECOVERY_VAULT_TOKEN="$(gcloud auth print-access-token)"
dotnet run --project cloud/Recovery -c Release -- \
  inventory --isolated inferno-racing-vault-ledger "$CUTOVER_ID" "$FENCED_AT" "$FENCED_AT" \
  "$SECURITY_DIR" "$MANIFEST"
unset INFERNO_RECOVERY_VAULT_TOKEN
# Configure INFERNO_RECOVERY_SOURCE_DATABASE for the verified frozen source.
dotnet run --project cloud/Recovery -c Release -- \
  cutover --isolated "$CUTOVER_ID" "$SECURITY_DIR" "$MANIFEST" "$CUTOVER_SEAL_FILE"
```

Store the cutover seal, its manifest, and private operational proof under the vault's
retained `inferno-racing-vault-rehearsals/coverage/` prefix, using unique names and create-only uploads.
For example, under the dormant account:

```bash
gcloud storage cp "$CUTOVER_SEAL_FILE" \
  "gs://inferno-racing-vault-rehearsals/coverage/$CUTOVER_ID-seal.json" --if-generation-match=0
gcloud storage cp "$MANIFEST" \
  "gs://inferno-racing-vault-rehearsals/coverage/$CUTOVER_ID-manifest.json" --if-generation-match=0
```

Trigger a new managed backup while the source remains fenced. Verify its consistency
time is at or after the cutover and that it contains the sealed baseline. Record its
backup resource ID, successful restore and recovery-point time. A pre-cutover backup
alone has no independent guarantee about the end of the source's security history.
Do not expire the only usable baseline evidence. Refresh the cutover seal under a new
verified fence and take a new usable backup before its retention expires.

Reopen only after the recovery checks and owner's readiness decision, with all writers
still enforcing the protocol. Resume only the reviewed current schedules and service
revisions. For every subsequent production release, preserve independently the release,
active image/configuration and writer verification, including proof of completed
migration and absence of old writer routes or executions. Keep those records current
through the lifetime of the cutover seal. A gap or unverified writer interval invalidates
the claim of complete coverage. Repeat the fenced backfill and cutover with the source
available to establish a new baseline. Never roll back to a release or set a switch
that allows a ledgered commit without the Osaka intent; if a release cannot proceed,
keep affected traffic fenced until the protected writer is repaired.

### Security-change failures during normal operation

Once the cutover switch is on, a security change that cannot durably record its intent
in Osaka is rolled back. A credential or membership may remain usable until a new
attempt succeeds. This availability limitation is approved in #433 ruling 114.

| Response or outcome | Operator action |
|---|---|
| `503 protection-not-applied` | The intent upload failed or PostgreSQL refused the commit. The change rolled back. Existing access may remain usable. Resolve the failure before retrying. |
| `503 protection-incomplete` | The database committed, but a matching independent confirmation is missing or unconfirmed. Check authoritative state and run the confirmation drain; avoid reissuing a completed action. |
| `503 protection-unknown` | Commit outcome is uncertain. Wait for the transaction to settle and reconcile the authoritative ledger and independent objects before retrying or acknowledging protection. |

A lost intent-upload response can leave an intent object even though the transaction
rolled back. A lost commit response can leave a true committed operation with no
confirmed commit object. Treat pending or failed drain executions as an incident and
inspect the corresponding operation in restricted records. While the source survives,
confirm its settled outcome, recreate matching pairs for committed operations and keep
unmatched rolled-back intents as evidence. Do not infer rollback from a restored older
snapshot. If the source is lost, use the bounded quarantine rules in the next section.

## 6. Recovery rehearsals and recorded results

Use a disposable recovery project under the independent account, with the Cloud SQL and
Backup and DR APIs enabled. Keep Firebase, public services, job scheduling, production
service identities and mail sending disconnected. Recreate identities and the required
configuration only inside the isolated project. Follow the
[offline replay and recovery procedure](../../../cloud/Recovery/README.md) and keep its
access gate closed until all security coverage checks succeed. Choose the actual
backup resource ID and consistency time from the independent vault. When the source
is still available, fence it, drain confirmations and collect a final authoritative
seal. When it is lost, use a cutover seal only if the selected backup contains the
baseline and independent evidence proves uninterrupted enforcement since that cutover.
Record loss/fence confirmation and verify the original source cannot become active
again. Never create a final source seal from an older restored database.

Export the independent protocol records with `inventory`, including a generation-pinned
download and a second complete list. Use the real chosen `BACKUP_ID`, UTC consistency
time `POINT_AT` and verified final `FENCED_AT` (source stopped or confirmed lost). The
inventory must be fresh and tied to that recovery point. Keep the export and manifest
restricted. Follow the recovery CLI's final-seal or source-loss procedure.

```bash
# From the repository root under the dormant account, with fresh private export paths.
export INFERNO_RECOVERY_VAULT_TOKEN="$(gcloud auth print-access-token)"
dotnet run --project cloud/Recovery -c Release -- \
  inventory --isolated inferno-racing-vault-ledger "$BACKUP_ID" "$POINT_AT" "$FENCED_AT" \
  "$SECURITY_DIR" "$MANIFEST"
unset INFERNO_RECOVERY_VAULT_TOKEN
```

When the authoritative source is fenced and available, run the recovery executable's
`seal` command against that source, then its `replay` command against the isolated
restored target with the same backup identity, files, manifest and final seal. For
source loss, with the independently stored cutover seal and a fresh manifest tied to
the selected backup, run `replay-loss` against the target as described in the recovery
procedure. Run the appropriate command only with that procedure's verified isolated
connection and inputs. Keep the final seal, where available, in retained independent
coverage records.

```bash
# Source available: set INFERNO_RECOVERY_SOURCE_DATABASE to the frozen source first.
dotnet run --project cloud/Recovery -c Release -- \
  seal --isolated "$BACKUP_ID" "$SECURITY_DIR" "$MANIFEST" "$FINAL_SEAL_FILE"
# After verifying INFERNO_RECOVERY_TARGET_DATABASE identifies the isolated restore:
dotnet run --project cloud/Recovery -c Release -- \
  replay --isolated "$BACKUP_ID" "$SECURITY_DIR" "$MANIFEST" "$FINAL_SEAL_FILE"
# Source lost: with verified cutover evidence, run this on the isolated target instead.
dotnet run --project cloud/Recovery -c Release -- \
  replay-loss --isolated "$BACKUP_ID" "$SECURITY_DIR" "$MANIFEST" "$CUTOVER_SEAL_FILE"
```

Missing inventory pages, changed generations, malformed or contradictory
operation payloads, a stale inventory, a pre-cutover recovery point, a missing baseline,
a point outside the independent ledger's 365-day retention window, or uncertain writer
coverage keep the entire service closed. If an old object has expired, the recovery
tool must establish its complete source operation is already in the selected backup.
Unpaired confirmations are also incomplete evidence.

Confirmed operations are replayed before admitting anyone. An intent without a matched
commit confirmation is uncertain when the source is gone. Use its identifiable affected
rights to bound quarantine: close the relevant account, credential, membership or team
until verifiable reauthorization, preserving the underlying data. Treat ownership and
address changes conservatively and never send recovery to a restored former address.
An unmatched deletion intent does not establish that a deletion committed. If uncertainty
cannot be bounded or complete coverage cannot be established, close the whole service.
Invalidate restored session material, invitations, codes, ceremonies, recovery links and
operator approvals. Verify unaffected current access and team isolation before admitting
anyone, and record every quarantine and reauthorization step.

Export the independent operator log and, separately if required, the archive of primary
ledger copies into new empty private directories. Only `inventory` supplies the direct
protocol evidence. Preserve originals and keep archive bytes out of the `SECURITY_DIR`.

```bash
umask 077
mkdir -p "$RECOVERY_DIR/ledger-archive" "$RECOVERY_DIR/operator-log"
gcloud storage rsync --recursive --checksums-only \
  gs://inferno-racing-vault-ledger/archive "$RECOVERY_DIR/ledger-archive"
gcloud storage rsync --recursive --checksums-only \
  gs://inferno-racing-vault-operator-log "$RECOVERY_DIR/operator-log"
```

Check all copy exit statuses and inventory before replay and compare operator history
with the source when available. Keep the temporary export restricted and remove it after
the drill. Use that export only for the isolated recovery.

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
   coverage refusal and operator history checks required by #435 C3. In disposable tests
   interrupt the intent write or lose its acknowledgement and verify no commit, including
   revocation. Interrupt after durable intent and before commit, during uncertain commit,
   and after commit before confirmation. Lose the source in each case. With the source
   present, reconcile and retry committed pairs. With it absent, prove confirmation replay
   and bounded quarantine of unresolved intents, without applying tentative deletions.
   Confirm later role, ownership, address and credential changes cannot resurrect former
   access; unaffected teams remain isolated and can reopen with current verified rights.
   Repeat replay and test missing or conflicting objects, source-only archive evidence,
   and a backup predating the protected cutover. Prove an unprotected revision or command
   cannot write during or after the fenced activation and demonstrate the refusal to roll
   back to unprotected operation. Record remaining uncertainty explicitly. Measure time
   until safe service, even when ordinary database recovery finished sooner. Record
   failure if safe service could not be opened within the objective.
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

Write a private JSON report per drill to `gs://inferno-racing-vault-rehearsals/reports/`, with a
unique UTC timestamp and suffix `-ok.json` only if the complete drill passed, or
`-failed.json` otherwise. Record the tested scenario, source and restore region, source
backup/consistency time, observed data loss, extra rollback loss, start and safe service
times, isolation and replay results, alert delivery, cleanup and costs. The report marker
is for scheduling and health only. Follow the replay procedure to authorize reopening.
Use a new report name per completion; for a passing drill the upload is:

```bash
gcloud storage cp "$RECOVERY_DIR/report.json" \
  "gs://inferno-racing-vault-rehearsals/reports/$(date -u +%Y%m%dT%H%M%SZ)-ok.json" \
  --if-generation-match=0
```

Use `-failed.json` for all incomplete or failed drills. Include the three scenarios in
one monthly report, with these fields for each: `scenario`, `backup_consistency_time`,
`incident_time`, `restored_to_time`, `safe_service_time`, `data_loss_minutes`,
`additional_rollback_loss_minutes`, `elapsed_minutes`, `checks`, `cleanup`, `cost_usd`.
Record each failed or unavailable check explicitly. A complete report also records the
date, outcome, alert delivery, independent inventory and seal identifiers, coverage
verification, interrupted-write outcomes and the scopes of any quarantine. Keep seals
and coverage records outside `reports/` so the status check considers only monthly drill
results. Publish only sanitized results and the owner's
readiness decision on #435.

## 7. Lock retention after rehearsals and owner approval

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

## 8. Cost and acceptance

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
