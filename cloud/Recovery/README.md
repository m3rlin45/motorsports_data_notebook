# Database recovery (#435 C3)

The offline recovery executable in this directory is built and tested with the cloud
solution. Normal Cloud Build releases, Cloud Run services and scheduled jobs do not
ship or invoke it. It operates as the existing migration role using an IAM-authenticated
connection through the Cloud SQL connector. See [the infrastructure guide](../../infra/README.md)
for provisioning and vault administration. The recovery operator keeps all exports,
connection details and rehearsal records in restricted storage.

## Before restoring

1. Identify the database backup or point-in-time recovery point and record its Google
   Cloud resource identifier and timestamp. Record why this point precedes corruption
   if rolling back for that reason. The restored point must contain migration
   `0015_security_ledger`, applied on the source before the selected point. Earlier
   points have no transactional security ledger and cannot pass this procedure.
2. Fence production before the final ledger inventory. Stop user traffic, operator
   traffic, background schedules and manual commands. Stop or drain all executions and
   revisions with database or bucket write rights and prevent new ones from starting.
   Keep the original database isolated. Verify the fence in Cloud Run, Scheduler, IAM
   and the database's active connections. The source may subsequently be unavailable.
3. If the authoritative source is available and its ledger is intact, drain its pending
   security ledger entries using the sign-in job command `security-ledger`. During this
   operation the ledger writer is the sole allowed workload. Fence it again before
   creating the coverage seal. Export the security ledger from the independent vault
   with the dormant account, including object contents and names under `security/`.
   Retain the independent operator log as well, including `actions/` and `break-glass/`
   objects. Record object generations and verify successful downloads. Compare the
   operator-log inventory and content against the source where it is available.

   If the source vanished before it could be fenced and inventoried, the available
   vault objects cannot establish the end of history. A security change may have
   committed while its copy was interrupted. A healthy last replication, an empty queue
   in a restored backup, object timestamps and an absence of errors cannot establish
   that no later changes occurred. Keep the whole service closed pending independent
   evidence of coverage and the owner's recovery decision. A fresh seal requires the
   actual final authoritative source. The restored database cannot supply one.
4. Use the independent operator's verified connection to the original source. Check the
   connector's actual project, region and instance against the selected backup's source
   metadata. Retain evidence of the fence, backup identity, source identity, export
   inventory and ledger installation. Run the seal operation only while the source is
   fenced. Keep it fenced thereafter. The tool checks for other database clients, but
   prevention of new clients and verification of instance identity are operational steps.

```bash
# Run from the repository root with the IAM-authenticated connector already running.
# Set INFERNO_RECOVERY_SOURCE_DATABASE in the restricted operator environment.
# BACKUP_ID is the recorded backup ID or the source instance and PITR timestamp.
# SECURITY_OBJECT_DIRECTORY contains the event-ID directories directly beneath security/.
dotnet run --project cloud/Recovery -c Release -- \
  seal --isolated "$BACKUP_ID" "$SECURITY_OBJECT_DIRECTORY" "$SEAL_FILE"
```

The seal records the frozen source's full event inventory, its ledger installation
stamp, the selected backup ID and the seal time. It verifies the independent event
contents, allowing identical create-only retries. Store the seal with the independent
recovery records under the dormant account. If the source resumes writes, the seal is
invalid for reopening; repeat the freeze and inventory. A seal made against a restored
copy or an old inventory is insufficient.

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
3. Rebuild the replacement primary ledger and operator-log buckets with the still-retained
   objects from the independent exports, preserving names and contents. Use the approved
   recovery identities, create-only uploads and restricted transfer storage. The original
   database's copy markers refer to its original primary bucket and do not populate a new
   one. Confirm the replacement bucket inventory against the independent export. Keep
   the protected independent copies intact.
4. Verify the connector now addresses the recovery instance, independently of the
   source connection. Download the independent seal and security objects again. Run
   replay against the isolated target using the same recorded backup identifier.

```bash
# Set INFERNO_RECOVERY_TARGET_DATABASE in the restricted operator environment.
dotnet run --project cloud/Recovery -c Release -- \
  replay --isolated "$BACKUP_ID" "$SECURITY_OBJECT_DIRECTORY" "$SEAL_FILE"
```

An error, missing seal, inconsistent event ID/payload, missing recent copy, different
ledger installation or a target inventory inconsistent with the frozen source keeps
traffic closed. The ledger's 365-day copy retention may remove genuinely old objects.
Such an event must already occur in the target's transactional ledger if its independent
copy has expired. Every event absent from the snapshot needs the independently copied
payload. This applies regardless of event age. The transaction commits all replay and
invalidation together. The executable never moves traffic, starts a job or sends mail.

The replay compares event IDs present in the restored database with the source inventory.
The capture triggers write those events in the same transactions as access changes. An
ID absent from the snapshot denotes a change to reconcile. Replaying the same input
again is safe while the system is isolated. The copied source event identities are
retained in the recovered ledger so the next recovery can establish continuity.

| Missing change | Recovery treatment |
|---|---|
| Account deleted | Remove the account and its memberships. Where it appears as a restored owner, close its team for verification first. Keep team-owned rows and authorship. |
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

The PostgreSQL tests in `cloud/Tests/RecoveryReplayTests.cs` clone a database with two
teams before security changes, then mutate the original under the real sign-in role and
capture triggers. They export ledger events using the storage writer's wire format. An
incomplete independent copy must refuse the seal and replay. Successful replay checks
restored membership and credential revocation, removal followed by reinvitation, stale
mailbox refusal, transfer followed by account deletion, preserved team rows and operator
records, repeated replay and fresh sign-in through the real team guard. These tests run
against a throwaway PostgreSQL server and do not access Google Cloud.

This local rehearsal cannot establish real cross-project permissions, backup/restore
support, a source's production fence, the cloud account separation, elapsed recovery
time or recurring cost. C1, C2 and C4 require their actual independent rehearsals and
recording before the owner can decide readiness.
