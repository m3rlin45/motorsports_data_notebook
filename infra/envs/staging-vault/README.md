# Staging vault validation plan

**Status: pending live verification.** Use this checklist for [#435](https://github.com/m3rlin45/motorsports_data_notebook/issues/435) and the [approved rollout](https://github.com/m3rlin45/motorsports_data_notebook/pull/923#issuecomment-7940088916). This first rollout proves infrastructure independently of the writer. The application drill at the end has a separate entry condition.

The owner authorizes billing, the test window and temporary permission changes. The staging pipeline applies infrastructure from the reviewed merge. The operator runs the checks and records results. Use synthetic data, UTC times and a unique run ID. Keep logs, principal names, object contents, tokens and connection strings private. No production identity, production backup or real customer data belongs in this exercise.

**Stop at the first failed or inconclusive check.** Restore any suspended grant or schedule, confirm healthy backups and alerts, clean up test resources, then repeat that check. Never force an apply, lower retention, lock a policy, or give the pipeline production vault access to get past a failure.

## 1.0 Before the first merge

- [ ] Confirm `just cloud-infra-check` passes on the exact revision. Check the staging source project is `inferno-racing-staging`, the instance is `main` in Tokyo and the staging sign-in service account exists. Record PostgreSQL version, tier, deletion protection, standard backup IDs, PITR range, last successful restore and current costs.
- [ ] Create the separate project `inferno-racing-staging-vault` and link the approved billing account. Enable Service Usage, Cloud Resource Manager, IAM, Storage and Monitoring. Create private versioned bucket `inferno-racing-staging-vault-tofu-state` in Osaka with uniform access and public access prevention. Use the `vault` state prefix. Set a budget alert and record its recipient privately.
- [ ] In the staging vault project create exactly one enabled **email** channel with display name `Vault owner` for the staging owner. Complete verification if required. Prove receipt in step 1.4. The pipeline discovers the channel and passes its opaque resource name to OpenTofu.
- [ ] Grant the existing staging pipeline identity only the staging vault permissions listed below. Verify the pipeline can initialize its backend and plan against the empty project using the same channel input. Check the plan targets the staging vault and grants only staging sign-in the ledger creator role. Stop if there is existing unmanaged state or any production change.

### Pipeline access to validate

Review effective rights for `pipeline@inferno-racing-staging.iam.gserviceaccount.com` in the **staging vault project only**. Verify each required API call under that identity. Record denials for review rather than escalating to project owner.

| Capability | Candidate grants to verify |
|---|---|
| Project lookup, API activation and lien | `roles/browser`, `roles/serviceusage.serviceUsageAdmin`, `roles/resourcemanager.lienModifier` |
| Backup vault and plan, state and bucket management | `roles/backupdr.editor`, `roles/storage.admin` |
| Create service identities and run workflows on schedule | `roles/iam.serviceAccountAdmin`, `roles/iam.serviceAccountUser`, `roles/workflows.admin`, `roles/cloudscheduler.admin` |
| Configure alert policies and find the owner channel | `roles/monitoring.alertPolicyEditor`, `roles/monitoring.notificationChannelViewer` |
| Grant the check and scheduler their roles | A [conditional project IAM grant](https://docs.cloud.google.com/iam/docs/setting-limits-on-granting-roles) allowing policy edits only for `roles/backupdr.backupvaultViewer` and `roles/workflows.invoker` |

For that last grant restrict `roles/resourcemanager.projectIamAdmin` using the condition below. Confirm the pipeline can read project IAM and can grant only those roles. Check for broader grants inherited through groups or the organization.

```text
api.getAttribute('iam.googleapis.com/modifiedGrantsByRole', []).hasOnly(['roles/backupdr.backupvaultViewer', 'roles/workflows.invoker'])
```

## 1.1 Inspect the pipeline apply and repeat plan

- [ ] Check the staging build revision matches the merge. The channel lookup, vault apply, normal staging apply and final drift checks must succeed. Record the build reference and both plan exit codes. Require zero changes from each repeat plan. With no settings file and the channel supplied by the pipeline, a plan must keep monitoring. Without a channel, planning must refuse before any apply.
- [ ] Inspect the Osaka backup vault, project lien, private ledger bucket and Tokyo plan. Expect a backup every 12 hours, 14 days of enforced backup retention, seven days of PITR logs, one-day **unlocked** object retention and a day-43 lifecycle rule. There is no staging rehearsal workflow, transfer job, operator-log replica, standby database or VM.
- [ ] Confirm an unassociated database raises the backup alert. Record incident and receipt times. The next step should clear it after the first good backup.

## 1.2 Prove the backup path

- [ ] First rehearse conversion and fallback on a disposable instance matching the deployed version and tier. Prove the old backup is restorable, inventory the PITR window before and after conversion and keep deletion protection. If conversion would leave a recovery gap, stop. Follow the [association and fallback procedure](../vault/README.md#backup-association-and-fallback).
- [ ] Associate staging with `staging-main`. Observe the first full backup **and the next scheduled incremental** in Osaka. Record IDs privately, consistency times, bytes and costs separately. Verify the newest successful consistency point is less than 20 hours old. Check the next pipeline plan is clean and backup failure mail has cleared.
- [ ] Use a disposable Tokyo PITR clone to check two distinguishable synthetic application changes straddling the chosen restore point. The earlier change must be present and the later change absent. Verify the recoverable gap is at most five minutes. Measure time to a usable isolated clone and compare to two hours. Remove it.

## 1.3 Recover in Osaka

- [ ] Start the timer at simulated loss. From the vault backup alone restore into a new isolated Osaka instance. Do not route traffic, run scheduled jobs, send mail or reuse the live connection. Use no Tokyo source reads during recovery.
- [ ] Check region, schema, consistency time and synthetic markers from two teams. Check each team sees only its own records. Compare loss and elapsed time against 24 hours each. Record restore and cleanup costs. Delete the throwaway instance and verify no test compute remains. This proves backup restoration only. Authorizing restored service access requires the later application drill.

## 1.4 Prove the owner notices a loss

- [ ] Inspect the half-hourly check. Cause a controlled failure in a quiet staging window by temporarily withdrawing the backup agent's source grant for one scheduled backup. Record the last good point, failed job, workflow execution, incident and delivered email. Require mail within 24 hours of losing protection. Keep an unrelated staging test incident open to prove independent delivery.
- [ ] Leave the backup incident open long enough to receive a reminder the next day. Agree the maximum interruption and recovery contact beforehand. If the window ends early, restore the grant and record an incomplete test. Restore the grant, verify the next backup, successful check and closure. Repeat failure after closure with another alert open and verify a new notification.
- [ ] Independently pause the scheduler for more than 90 minutes. Verify the stopped-check incident and email even when no workflow finishes. Resume scheduling, confirm successful executions and incident closure. Verify a clean plan. Never use an application outage as a substitute for testing the vault alarm.

## 1.5 Prove separation and clean up

- [ ] Under staging sign-in create a unique synthetic object under `probe/<run-id>/` once. Retry the same name without a creation precondition, then attempt read, list and delete. Require permission denials. Have a separate observer verify the original generation and contents remain. Repeat deletion and replacement after one day to distinguish IAM denial from a retention refusal.
- [ ] With production-like **test** principals that lack staging administration, verify effective denial of retention changes, bucket or backup deletion, backup alteration, impersonation, lien removal, billing changes and stopping monitoring. Use disposable equivalents for destructive requests. Confirm that a denial reflects the intended control, not a malformed request. Never jeopardize shared backups, state or billing.
- [ ] After retention expires, have the staging administrator delete only the recorded probe generations. Verify all temporary grants, schedules, clones and instances are reconciled, the plan is clean and backup and PITR remain healthy. Measure storage, monitoring and transfer costs, with one-off costs separated. Get owner sign-off before moving to [phase 2](../vault/README.md#phase-2-production-vault).

Allow multiple days for the backup cycles, reminder and retention checks. Budget seven days of metering across both vaults before application work starts. A successful deployment alone completes none of these checks.

## Later staging drill after both vaults pass

Only after phases 1 and 2 and the reviewed application changes have passed local tests, deploy the writer and drain against the staging vault. Use two synthetic teams. Require all of the following before a production release.

1. Change a role and revoke a passkey. Inspect each matching intent and confirmation by operation ID in Osaka. Disconnect a caller after the intent and verify commit and confirmation continue. No Tokyo ledger mirror or Osaka operator log should exist.
2. Temporarily withdraw the staging writer's create grant. Require refused removal with unchanged access, ordinary sign-in still working and break-glass still available. Restore the grant and retry. Interrupt confirmation after commit in a controlled test path and prove the drain repairs the missing copy without repeating the change. Verify no pending operations remain.
3. Restore a backup from before revocations into isolation. Test live-source replay with no vault access and source-loss replay with no live database access. Run each twice. Check old sessions, stale recovery links, removed members, revoked passkeys and revoked uploader tokens fail. Reinvite only through fresh authorization. Surviving owners must sign in afresh and cannot cross team boundaries. For uncertain intents require an operator-visible ID and closed scope. **Keep device traffic closed if a revoked token is accepted.**
4. In staging alone, place a malformed test object under `security/` during the isolated drill. Require refusal naming the exact object. Repeat with an operator-recorded exclusion, verify its report and conservative access checks, then remove the object after retention expires. Confirm clean inventory, no pending drain work and no test compute left. Repeat this drill after recovery tool changes.

## Private evidence sheet

Use one row per attempt. Record actual UTC values and a restricted evidence reference, including for failures. Leave a test pending until the observation is made. Keep the sheet outside the repository.

| Step | Revision and run ID | Start / end UTC | Expected and observed result | Evidence, loss, duration and cost | Cleanup verified by | Pass, fail or pending |
|---|---|---|---|---|---|---|
| 1.0 Preflight | | | | | | Pending |
| 1.1 Apply and drift | | | | | | Pending |
| 1.2 Backups and PITR | | | | | | Pending |
| 1.3 Osaka restore | | | | | | Pending |
| 1.4 Failure, reminder and absence | | | | | | Pending |
| 1.5 Separation and cleanup | | | | | | Pending |
| Later application drill | | | | | | Pending |
