# Database recovery (#435 C3)

The offline recovery executable in this directory is built and tested with the cloud
solution. Normal Cloud Build releases, Cloud Run services and scheduled jobs do not
ship or invoke it. It operates as the existing migration role using an IAM-authenticated
connection through the Cloud SQL connector. See [the infrastructure guide](../../infra/README.md)
for provisioning and vault administration. The recovery operator keeps all exports,
connection details and rehearsal records in restricted storage. Build the Release executable
before setting any recovery connection or vault token environment variables.

## Establish independent protection at cutover

With vault protection enabled, ledgered source transactions must obtain an independent
Osaka intent receipt before PostgreSQL commits. A matching confirmation follows commit.
A failed or ambiguous intent upload rolls back the change, including revocations. A
missing confirmation leaves an independently visible intent with an uncertain outcome.
This is the availability tradeoff approved in #433 ruling 114 and #435 C3.

Before accepting a recovery point as protected, the dormant administrator must record
an independently verified cutover for the authoritative source database. This is an
operational step while the source is available and its ledger is intact.

1. Fence all public and operator traffic, schedules and manual commands. Verify the
   active and runnable Cloud Run revisions, commands, database write identities and
   configuration. Every ledgered writer must enforce the pre-commit intent requirement;
   prevent all older revisions and unprotected writers from committing. Record the source
   instance resource identifier, the gated release, the fence time and the effective IAM
   evidence independently. A future rollback or disabled protection switch invalidates
   this coverage unless a new fenced cutover is established.
2. Run the sign-in command `security-ledger backfill` to backfill all the committed source
   operations with matching retrospective intent and confirmation objects in Osaka.
   Retrospective pairs prove the source's existing commitments at cutover; they do not
   establish that older transactions required a pre-commit receipt. Keep other writers
   fenced, then stop the drain and verify that no source clients or jobs remain.
3. Download a complete generation-pinned listing of the independent vault's `security/`
   prefix. Only version 2 operation objects belong under this prefix. The `inventory`
   command lists all pages, reads each exact object generation, records its SHA-256, and
   requires an identical listing again before emitting a manifest. Use a new directory
   and manifest path for each inventory. Incomplete listings, unexpected objects or failed
   downloads stop recovery; archived legacy objects belong outside `security/`.

```bash
# Run from the repository root; build before providing short-lived credentials.
dotnet build cloud/Recovery -c Release
# Run under the dormant vault administrator's authorization.
# Set INFERNO_RECOVERY_VAULT_TOKEN privately to a short-lived authorized OAuth token.
# CUTOVER_ID identifies the independently recorded cutover; FENCED_AT is its UTC fence time.
dotnet run --no-build --project cloud/Recovery -c Release -- \
  inventory --isolated "$VAULT_BUCKET" "$CUTOVER_ID" "$FENCED_AT" "$FENCED_AT" \
  "$SECURITY_OBJECT_DIRECTORY" "$MANIFEST_FILE"
unset INFERNO_RECOVERY_VAULT_TOKEN
```

4. Connect through the Cloud SQL connector to the actual frozen original source. Verify
   project, region and instance against the independently recorded source resource. The
   following command compares complete committed operation groups against all the vault
   intents and confirmations. It requires every source operation to have both matching
   objects at cutover, and records also the intent-only attempts absent from the settled
   source as aborted. Store the seal, verified manifest and operational evidence in
   restricted independent recovery storage. The database restored from a backup cannot
   supply this cutover seal.

```bash
# Set INFERNO_RECOVERY_SOURCE_DATABASE to the verified, IAM-authenticated source connection.
dotnet run --no-build --project cloud/Recovery -c Release -- \
  cutover --isolated "$CUTOVER_ID" "$SECURITY_OBJECT_DIRECTORY" "$MANIFEST_FILE" "$CUTOVER_SEAL_FILE"
```

5. Take and identify a protected backup after the cutover seal time. Keep the seal and
   its supporting evidence while any recovery points depend on it, and maintain evidence
   of uninterrupted enforcement at later releases. Reopen source traffic only under the
   gated writer configuration. An independently verified cutover cannot be reconstructed
   after source loss from an empty vault prefix or a restored ledger alone.

## Before restoring

1. Identify the database backup or point-in-time recovery point and record its Google
   Cloud resource identifier and UTC timestamp. Record why it precedes corruption if
   rolling back for that reason. The restored point must contain migration
   `0015_security_ledger` from the original source. For a source lost before a final seal,
   choose a point taken after the independently verified cutover.
2. Confirm the original source cannot accept further security writes. If available,
   fence user and operator traffic, schedules, manual commands and all running or runnable
   writers. Record the final fence or independently verified loss time. If the source is
   gone, independently verify the continuously enforced protected configuration from
   cutover until disappearance. If that history is uncertain, keep the whole service
   closed. A recent replication timestamp or the absence of error alerts is insufficient.
3. If the source still exists, reconcile its settled ledger through the retry job to
   finish pending confirmations, then fence the job again. The final source seal can
   also reconcile an operation with only an intent against its complete committed source
   rows. Intent-only operations absent from the settled source are aborted.
4. Export the independent vault prefix afresh from the dormant account after the final
   fence, binding the inventory to the chosen backup and its actual timestamp. The
   executable verifies the exact names, generations and hashes from this independent
   export. Retain the manifest in the independent recovery records alongside the seal.
   Keep the independent operator log as well (`actions/` and `break-glass/` objects),
   compare its inventory and content to the source where available, and record the fence
   and backup identity evidence. The executable cannot establish cloud instance identity,
   writer enforcement or the external fence by itself.

```bash
# Set INFERNO_RECOVERY_VAULT_TOKEN afresh with the dormant administrator before inventory.
# BACKUP_ID is the backup resource ID or source resource and PITR timestamp.
# BACKUP_AT and FENCED_AT are the independently verified UTC timestamps (ISO 8601).
dotnet run --no-build --project cloud/Recovery -c Release -- \
  inventory --isolated "$VAULT_BUCKET" "$BACKUP_ID" "$BACKUP_AT" "$FENCED_AT" \
  "$SECURITY_OBJECT_DIRECTORY" "$MANIFEST_FILE"
unset INFERNO_RECOVERY_VAULT_TOKEN
```

If the final authoritative source remains available, verify its actual connector instance
and seal its last committed inventory before it becomes unavailable. Keep the source
fenced thereafter. The tool checks for other database clients; the operator's fence
prevents new clients and provides independent coverage evidence. If the source resumes
writes, remake the final inventory and seal. A restored database cannot provide this seal.

```bash
# Set INFERNO_RECOVERY_SOURCE_DATABASE for the verified isolated source.
dotnet run --no-build --project cloud/Recovery -c Release -- \
  seal --isolated "$BACKUP_ID" "$SECURITY_OBJECT_DIRECTORY" "$MANIFEST_FILE" "$SEAL_FILE"
```

## Restore and replay

1. Create a new isolated Cloud SQL instance in the recovery project and region from the
   recorded point. Keep its endpoint private to the recovery operator. Prevent serving
   traffic and stop all normal background work. Provision service identities and IAM
   database logins for the recovery project using the infrastructure definitions and
   normal guard/migration steps. Reconcile schema, grants and service configurations
   for the selected release. The migration job must preserve the original ledger
   installation timestamp. This version of the offline program accepts schema version 15;
   later schema versions must extend the replay program and rehearsal together. A newly created ledger table is insufficient evidence.
2. Recreate the needed service configuration from the repository and approved runtime
   settings: Firebase/IAP routing, relying-party IDs and allowed origins, database
   connection settings, security ledger and operator log bucket destinations and the
   environment's send-only mail key in Secret Manager. Use newly issued runtime IAM
   tokens and operator authorization. Keep public traffic and real mail delivery fenced
   until the data and isolation checks finish. The recovery project needs its own
   restricted IAM and billing configuration; the production pipeline must never gain
   vault administrator access.
3. Rebuild the replacement primary ledger and operator-log buckets from retained
   independent evidence. Preserve the independent protected namespace and the archive
   of primary copies. The primary uses `source/` for committed operation mirrors; do
   not mirror an unresolved intent as a committed object. Copy markers on restored
   database rows refer to the original bucket. Verify replacement inventory and run the
   ledger drain before reopening. Keep the independent copies and attempted-action log.
4. Verify the target connector points to the isolated recovery instance, independently of
   the source. Obtain the verified inventory and corresponding seal from independent recovery
   storage. For a final authoritative-source seal use `replay`; otherwise use the earlier
   cutover seal with `replay-loss` and the fresh post-fence vault inventory.

```bash
# Set INFERNO_RECOVERY_TARGET_DATABASE to the verified isolated IAM connection.
dotnet run --no-build --project cloud/Recovery -c Release -- \
  replay --isolated "$BACKUP_ID" "$SECURITY_OBJECT_DIRECTORY" "$MANIFEST_FILE" "$SEAL_FILE"
# When no final source seal is possible, and post-cutover coverage is proved:
dotnet run --no-build --project cloud/Recovery -c Release -- \
  replay-loss --isolated "$BACKUP_ID" "$SECURITY_OBJECT_DIRECTORY" "$MANIFEST_FILE" "$CUTOVER_SEAL_FILE"
```

The protected objects use `security/<operation UUID>/intent-<attempt UUID>.json`
and `committed-<attempt UUID>.json`. Both contain version 2, the operation UUID and
its complete array of immutable version 1 events. Identical retries are deduplicated.
A confirmation without an identical intent, duplicate conflicting operation contents,
partial committed operation, unexpected object or missing download stops the entire
replay. A final-source seal binds to its validated export manifest. The loss path
requires the complete cutover baseline in the restored database, the same ledger
installation and vault, and the fresh independently listed inventory for the selected
point. A directory of local objects alone cannot establish coverage.

The source-loss path compares each complete operation by its UUID and event contents.
Confirmed pairs establish commit. A full matching committed operation already in the
transactional backup also proves commitment, even without a confirmation. An intent
absent from that backup proves neither commit nor rollback. Without a final source
seal, its affected rights are conservatively closed, its unconfirmed deletion does
not erase the account or its history, and no committed ledger rows are fabricated. A
final source seal can instead distinguish the committed and aborted outcomes using
its settled source inventory. Known aborted attempts stay attempts.

The vault retains the ledger objects for 365 days. Cutover requires matching pairs
for every committed source operation in its inventory. Keep the cutover seal and
baseline independently throughout the life of eligible backups. A source-loss
recovery point must be within 365 days of the fresh listing and after cutover. For
final-source recovery, an older operation absent from the independent export must
already exist in full in the restored transactional ledger. Every committed operation
absent from the snapshot needs its independent payload regardless of event age. If
expiry leaves an unmatched confirmation or an incomplete required operation, keep the
service closed. Do not weaken retention or prune evidence to make replay pass.

Replay is one isolated PostgreSQL transaction. It preserves the original operation and
committed event IDs so that repeating the replay and retrying the subsequent writer
are safe. The executable records counts of committed replay and unresolved attempts,
never moves traffic, starts a job or sends mail. Each event kind has a payload validator
and replay action in `Replay`. The tests hold this dispatch table to the critical event
kinds declared in the database security policy. Add a rule for every new critical event
before shipping its capture trigger. Unknown event kinds stop the restore.

| Missing change | Recovery treatment |
|---|---|
| Account deleted | For a proven committed deletion, remove the account and its memberships. Where it appears as a restored owner, close its team for verification first. For an unresolved intent, preserve the account, its address reservation and security history while clearing mailbox verification and restored keys. Keep team-owned rows and authorship. |
| Credential revoked or replaced by recovery | Remove the specific restored credential UUID. New credentials after the snapshot require fresh enrolment or recovery through a still-verified mailbox. |
| Address changed | Clear verification of the restored address and remove the account's restored credentials. Its address remains reserved. Assisted reauthorization needs independent proof of identity and of the current address. |
| Membership removed, role or scope changed | Remove the affected membership by team, account and membership UUID. Reinvitation creates a different grant. A missing ownership transition closes the whole affected team, retaining its data for verified reauthorization. |
| Team state changed | Close the affected team's memberships and suspend it where its existing lifecycle permits. |
| Support person removed | End the restored support-list entry. All temporary support memberships end during recovery. |
| New accounts, credentials, memberships, invitations or support grants | Withhold the absent grants. Their authorized creators can issue fresh grants after verification. |

Every restored sign-in, last use, page pass, code, WebAuthn ceremony, recovery and
address-change link, open invitation, operator session, enrolment and pending approval
is invalidated. Temporary support grants, including break-glass membership, end.
Operators must authenticate freshly through the independently authorized IAP identities.
An approved operator action still waiting is cancelled; an interrupted action gets an
explicitly unverified outcome. A preexisting completed outcome is preserved. The
independent operator log records attempted actions, and the ledger's `operator-action-ended`
event records a committed outcome row. Neither is proof that the requested underlying
operation succeeded. Keep that log and the recovered operator and team audit rows for
reconciliation. Never replay an operator-log attempt as an authorization to run an action.

## Checks before reopening

- Run the guard/migration catalog checks under the recovery project's identities. Check
  that the expected team and account records remain, the app and job IAM configuration
  does not reference the original project, and only approved operators can reach the
  master tool. Test the new database through its real application roles.
- Sign in freshly for the surviving accounts in both teams, prove their team isolation,
  and reject the former tokens, removed keys, memberships, mailbox recovery and pending
  approvals. Verify that closed teams and quarantined accounts cannot enter through
  another supported path. Check that account deletion kept its team data and that
  unauthorised support grants cannot open it. Review the independent operator log
  against the committed outcomes and recorded team audits.
- For affected rights, get verified reauthorization. Use the supported invitation and
  recovery operations where the restored account and rights allow them. If the current
  identity or ownership cannot be established, keep that account, membership or team
  closed. A verified repair of reserved addresses and closed ownership must be an
  owner-approved, audited recovery operation; the replay executable grants no rights.
- Drain the recovered ledger to the configured source and independent buckets before
  reopening. Verify its independent evidence and alerting. Record the selected recovery
  point, data loss, replay outcome and elapsed time, cost and cleanup with C4. Review
  readiness against the agreed recovery objectives. Release traffic only on the owner's
  recovery decision. Keep the source fenced, to avoid two active authorities.

## Local rehearsal

From the repository root, run the rehearsal before attempting a staging rollout.
It requires `just`, the .NET 11 SDK and PostgreSQL 18 (`initdb` and `pg_ctl`).

```bash
just cloud-recovery-e2e
```

The command starts a disposable PostgreSQL cluster on loopback, using its own
temporary data directory. It overrides any inherited test database connection.
If port 54528 is busy, choose another with
`INFERNO_TEST_POSTGRES_PORT=54529 just cloud-recovery-e2e`. The test deliberately
drops its source database. Always use the recipe with a free port.

`RecoveryEndToEndTests` runs the sign-in API against two teams. A test-only
Storage emulator receives the actual uploads from `StorageSecurityLedger`.
The rehearsal backfills the initial ledger, runs the compiled recovery
executable for `cutover`, then copies the database. It exercises an
unavailable intent write, a confirmed removal
and a committed removal whose confirmation never arrives.

After dropping the primary, the production inventory downloader reads the
independent bucket through a separate client. It downloads the writer's
original bytes. The test runs `replay-loss` twice to verify idempotence,
then checks access through the restored sign-in and web APIs.
The emulator and synthetic credentials exist only in the tests. The deployed
services and recovery executable keep their normal Google endpoints.

The same test is part of the cloud CI suite. A failure blocks the normal
staging deploy. A passing run covers application behavior with emulated storage.
Verify real cloud behavior separately with the
[vault rehearsal](../../infra/envs/vault/README.md#6-recovery-rehearsals-and-recorded-results).

### Additional recovery checks

The PostgreSQL tests in `cloud/Tests/RecoveryReplayTests.cs` clone two-team databases
before security changes using real capture triggers and the writer's version 2 wire
format. They exercise both final-source reconciliation and actual loss of the source
fixture after cutover, using transactions rolled back before commit and transactions
committed without confirmation. They verify no unconfirmed deletion erases an account
or fabricates committed ledger records, complete operation matching, rejection of old
or incomplete recovery evidence, original operation IDs and repeated replay. They also
check restored membership and credential revocation, reinvitation, mailbox refusal,
transfer followed by account deletion, preserved team and operator records and fresh
sign-in through the team guard. `RecoveryEvidenceTests.cs` uses controlled HTTP
responses to test paginated generation-pinned inventory, object hash verification,
conflicting attempts and partial or orphan confirmation rejection. The tests do not
access Google Cloud.

This local rehearsal cannot establish real cross-project permissions, backup/restore
support, a source's production fence, the cloud account separation, elapsed recovery
time or recurring cost. C1, C2 and C4 require their actual independent rehearsals and
recording before the owner can decide readiness.
