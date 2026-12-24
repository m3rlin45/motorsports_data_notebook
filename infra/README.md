# Cloud infrastructure and releases

Staging follows master after its checks pass. Production follows published releases. Both environments
run in Tokyo (`asia-northeast1`).

| | Staging | Production |
|---|---|---|
| Project | `inferno-racing-staging` | `inferno-racing-prod` |
| Main site | `staging.inferno.racing` | `inferno.racing`, `www.inferno.racing` |
| Hosting address | `inferno-racing-staging.web.app` | `inferno-racing-prod.web.app` |
| Sign-in site | `auth.staging.inferno.racing` | `auth.inferno.racing` |
| Sign-in Hosting address | `inferno-racing-staging-auth.web.app` | `inferno-racing-prod-auth.web.app` |

See the [previous infrastructure record](https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/infra/README.md)
for dated staging measurements, design history and earlier rollout results.

## Services, sites and production's switch

One image holds every service and job. Production takes the image staging ran for the same commit.
`command_of` in `cloud/deploy/steps/lib.sh` selects the program. Each service has its own Cloud Run
identity and database login.

| Program | Cloud Run | Pages |
|---|---|---|
| `cloud/Server/` | `server` | `cloud/web/`, on the project's default Firebase Hosting site |
| `cloud/SignIn/` | `signin` | `cloud/signin_web/`, on the `<project>-auth` site |
| `cloud/Master/` | `master` | Bundled from `cloud/Master/pages/`, served on its own IAP-protected `run.app` address |
| `cloud/Jobs/` | `jobs` | Hourly Cloud Run job |

The Phase B activation sets `identity = true` and `sign_in_domains` to `auth.inferno.racing`
in `infra/envs/production/main.tf` (#434). Production applies these settings on a published
release. The owner provisions the send-only key in production's existing Secret Manager slot
before release. The separate `mail_key` switch keeps the slot independent of identity
(#433, ruling 85).

For activation, verify production organization policies (#647), sizing, budget, DNS and
mail readiness (#527), then release the candidate that passed staging. Confirm working
production DNS and HTTPS, sign-in to the master tool through IAP and a clean second plan from
`settled`. Limit initial access to operator accounts. Before the first outside invitation,
remove the Resend setup connector, revoke its grant and decide backup and recovery readiness
under #435.

Deploy steps use the module's `services`, `sites` and `settings` outputs. The plans for both
switch positions are tested without Google Cloud in `infra/envs/*/tests/switch.tftest.hcl`. The
same image must start with or without the switched resources. With identity on, deploy sets
`INFERNO_ENVIRONMENT`; compiled settings in `cloud/Service/Deployment.cs` supply the origins
and relying-party ID. An unknown environment stops startup. Request `Host` and
`X-Forwarded-Host` are unsuitable for this purpose because the direct service address accepts
caller-supplied forwarded headers.

## The database

`infra/modules/platform/database.tf` declares a Cloud SQL PostgreSQL 18 instance `main` and
database `inferno` behind the switch. Both environments use shared-core `db-f1-micro`
with a 10 GB initial SSD and automatic growth up to 20 GB. The staging instance measured
19 of 25 connections available to the application (#433, rulings 60 and 78). Backups run
nightly with point-in-time recovery. Both plan and API deletion protections must be
lifted deliberately.

Cloud SQL enforces its connector, with no authorized network and no password for `postgres`.
Services use IAM database authentication through the Cloud Run socket. Two instance flags
suppress statement parameter logging so that token hashes stay out of logs. The logins below
are service accounts with `.gserviceaccount.com` removed from their database names. Roles and
grants are in `cloud/Schema/Roles.cs` and `Policies.cs`.

| Login | Role and scope | Connections |
|---|---|---|
| `dbsetup@…` | `cloudsqlsuperuser`, manages roles and schemas for `guard` | 1 |
| `migrator@…` | `migrator` owns tables and `guard_owner` owns functions | 1 |
| `server@…` | `team_role`, team tables through the guard | 8 |
| `signin@…` | `signin_role`, accounts, sign-in, and the commands it runs | 8 |
| `jobrunner@…` | `system_role`, bounded cleanup | 1 |
| `master@…` | `master_role`, operator identities, sessions and actions | 2 |
| [Support reader](#the-support-reader) | `support_role`, read-only entry to one team | 1 |

These are ceilings. `ConnectionBudget.cs` deliberately overcommits staging, with 22 available
to these roles against the instance's 19 (#433, ruling 82). Revisit sizing if traffic shows a
shortage. A login takes its role inside a transaction, with no inherited grants. `account`,
`team`, `operator`, `guard` and `setup` have explicit owners and privileges. Nobody is granted
the `public` schema. The Cloud SQL role `cloudsqliamserviceaccount` remains on the logins because
the API requires it and has none of our grants.

### Guard and migrate

Each deploy runs both jobs on its own image before service revisions receive traffic. Jobs
are executed by the pipeline and report through the execution. They are never retried separately.

- `guard` reconciles roles, logins, schemas, grants and policies. Drift from the same script
  is repaired and fails that run. With a new roles script its changes are applied and the run
  proceeds. New policy changes go to `migrate`.
- `migrate` runs the policy script, unseen migrations in order, the policy script again and
  the catalog check, together in one transaction (#443 K10.5). Files are wrapped with `$run$`
  and file-hash dollar quotes. A file containing either delimiter or forming one at the
  boundary is refused. A failed migration leaves the prior schema intact.
- The catalog checks the physical schema, ownership and grants, forced row-level security,
  triggers and other database rules. A difference needs a change to the migration or the
  rules that describe it. Reports from the jobs stay in the build log in the project.

### Team isolation and statement checks

The web server opens a read-write READ COMMITTED transaction as `team_role` and enters the
guard with the sign-in hash. The guard resolves the account, membership and team. Requests do
not choose a team. A guard refusal signs the caller out. Other guard failures return 503.
Each statement binds `@team` separately, and RLS is forced on every team table. Team columns
and index expressions have no statistics. If unauthorized analysis gathered statistics,
restoring the statistics target does not erase them. The owner investigates and clears the
affected statistics.

A membership write uses `MembershipWrite<TArguments>` and requires an actor in the transaction.
The trigger records the actor in the audit row. Account rows precede related rows in sign-in
transactions. Member mutations acquire accounts in ID order before the team and membership
locks. Sign-in's passkey lock and account deletion's final lock upgrade have their own
order documented in `cloud/Data/SignInDatabase.cs`.

- The database-alone tests use PostgreSQL under the real roles with no application statements.
  They enumerate team tables from the catalog and verify row isolation.
- The server-alone tests apply the real statements under their roles with team RLS off in
  the throwaway database. Matching row IDs across two teams expose missing `@team` bindings.
  Cross-team statements must be isolated by account. Add a sample under
  `cloud/Tests/ServerAloneSamples/` for each statement, with data in both teams for new
  team tables. Each sample must reach a row and leave the other team's rows alone.
- Statements belong in the data layer, with constant SQL, typed argument/row records and
  declared roles. The statement and published-assembly reference checks enforce the boundary,
  and allow the guard's own entry statements.
- Shipped migrations are never edited. New files are numbered and contain schema changes.
  Data changes run as jobs after deploy, team by team.
- `MigrationTextTests` checks the accepted DDL and runs each file against the seeded schema of
  its predecessors under the migrator role, with an event-trigger check. Add seeds for new
  tables. No row changes, whole-table rewrites, grants, procedures or arbitrary SQL.
- `just cloud-snapshot` regenerates the committed `cloud/Snapshot/schema.txt` and
  `statements.txt`. Read and commit the diff alongside the migration or statement change.
  Policies, grants, functions and triggers are outside the snapshot and need review.

### Raw upload catalog

`team.raw_file` records an original by its team's SHA-256 and retains the name, original
modification time, size, uploader and reservation and storage times. Two people can reserve the
same file independently. The first verified commit releases all remaining reservations for that
hash in the team. A pending reservation lasts 24
hours. The web server locks the team's anchor while admitting an upload, counting stored bytes
and unexpired reservations against the configured quota. Concurrent reservations use that same
lock. Only the uploader receives a pending resumable session. Scoped members and viewers
cannot reserve or commit uploads. A stored file can be identified by other members who may upload,
without a session credential. All unscoped team members can list stored files and their own
unexpired reservations by descending UUIDv7, 25 at a time. The list returns names, sizes,
upload status, uploader names and reservation and storage times. The support reader cannot
read the session URL.

Unscoped owners, admins and engineers can delete a stored file on the upload page.
Team → Restore files opens the separate restoration page for the next 14 days. The Team
link opens the app at `/#team/restore-files` without passing credentials between sites.
The app uses its current session and checks the role and team again.
Deleted files still count against quota. Owners and admins may purge immediately. The hourly
job purges expired entries. Purge releases quota and leaves the team digest to block automatic
resends (HTTP 410). It retires open transfers for cancellation and forgets device receipts.
Only an explicit browser re-import can replace a purged file. The digest stays blocked until
that upload commits. Physical deletion follows when the storage scan reaches the object.

### Device upload catalog

The sign-in service owns `team.device`. Its rows bind a credential hash to one membership.
Deleting the membership cascades to its devices, and losing an upload-approval role or
acquiring a scope revokes them in the membership transaction. Recovery of the account leaves
the team's devices linked. The device guard admits only unrevoked grants in active teams
whose qualifying membership remains live, within 180 days of contact. Contact requires an unambiguous pairing hash. Later requests also name the grant ID.

The server login takes `device_role` for a device request, with rights only on its guarded
entry functions. Every call checks the hash and grant ID and locks the grant for the duration
of its database transaction. A new per-device reservation in `team.device_upload` uploads
and verifies the bytes independently of other uploads. Commit records the helper ID on a
new original, deduplicates the team's stored digest and retains that helper's own stored
acknowledgement. Browser and device reservations share the anchor lock and quota.
The browser role can sum only the pending table's team, size, state and expiry columns.

Expiration reserves a new incoming object ID, leaving an expired session URI for cancellation.
The system role lists at most 100 cancellation candidates and releases a reservation after the
provider confirms cancellation. An outstanding session stays available to that cleanup after
its grant has been revoked or deleted. An expired reservation stops counting toward quota.

### Classifying application writes

Use `Statement<TArguments, TRow>.Read(sql)` for a query. For every write, choose
`Write(Security.Ordinary, sql)` or `Write(Security.Critical, sql)` explicitly. The
choice follows what the statement can change, including writes in a CTE, an upsert
or a statement with `RETURNING`. A query that just locks a row is a read.

Critical writes can change standing access or identity in a way that recovery must
preserve independently of the database backup (#435). Removing a passkey is critical.
Updating its usage counter is ordinary. The guard calls that record sign-in use
and clean up expired records, refresh device last-use times and maintain upload
reservations and scan cursors declare ordinary writes separately. Their exact SQL
and callers remain on the raw SQL allowlist.

Direct upload-device revocation is outside the current recovery event set (#436).
Keep device access closed after a restore until those grants can be verified.

When adding a mutation, review the table, operation, affected columns and writer
role against [SecurityPolicy.Writes](../cloud/Schema/SecurityPolicy.cs). CI checks
that each granted application write has exactly one classification, including
new columns covered by table-wide grants. Include a policy entry for each new
critical mutation and name its recovery event. Only the sign-in transaction path
can execute critical statements. Membership changes also require an actor.

The statement check inspects the compiled declarations and PostgreSQL plans. In
the disposable test database it plans writes again with protected privileges
withdrawn to check which columns the statement can change. A missing or incorrect
classification fails CI. Run `just cloud-snapshot` and review the classifications
in `cloud/Snapshot/statements.txt` together with the SQL.

[SecurityCapture](../cloud/Schema/SecurityCapture.cs) generates the ledger triggers
from the critical entries in this policy. For updates, it compares the old and new
values of the listed columns and applies any additional transition condition.
When adding a critical write, specify the event's IDs and categorical fields and
extend the PostgreSQL capture test to exercise the transition.

### The additive gate

`cloud/deploy/github/additive.sh` compares the schema snapshot against the PR base and latest
published release. `just cloud-additive [REV]` runs the check locally. The gate keeps the previous
release working during deploy and rollback. Add tables, nullable columns or columns with constant
defaults, and plain indexes. The gate rejects removals, changed types, defaults or nullability,
generated or identity columns, index changes and unsafe foreign keys to existing tables.

A new or changed constraint or new unique index can pass with a narrowly scoped line in a new
migration. Explain why the old release writes no row it would refuse.

```sql
-- additive gate: account.credential.credential_label_shape: the release before this one writes no label.
```

The gate refuses unused or duplicate lines, symlinks and wrongly named migration files.
The PR's gate code itself is subject to review. Separately, `LastReleaseStatementsTests`
checks old statements' argument and result types and generic plans under their roles on the
new schema. On CI it reads checkouts named in `INFERNO_RELEASED_STATEMENTS`. This catches
revoked rights and missing objects, but cannot prove write-time checks or trigger behavior.

### The job runner

`jobs-hourly` starts `jobs` at seven past each hour (Tokyo). The scheduler can start only that
job. One task, ten minutes, no automatic retry. The deploy's `scheduled` step sets the image
after the grants and service checks. The job's login has a 30-second statement timeout and
a ten-second idle-in-transaction timeout. To inspect its last execution, use
`gcloud run jobs executions list --job=jobs --region=asia-northeast1` in the project.
`gcloud run jobs executions describe EXECUTION --region=asia-northeast1` links to the log.

| Cleanup | Eligibility |
|---|---|
| Ceremonies and codes | Used or expired for one hour |
| Page passes | Expired for one hour |
| Recovery and address-change records | Used, ended or expired, and made over 48 hours ago |
| Sign-ins | Revoked or past expiry for 30 days of 24 hours |
| Sign-in last use | Sign-in no longer exists |
| Closed invitation address | Closed and made over 25 hours ago, past its counting window |
| Team audit and support-reader entries | Past 180 days |
| Operator records | Per-kind ages in `guard.operator_forget()` and [The master tool](#the-master-tool) |

The account sweep takes the oldest eligible row per statement in its own transaction,
up to 5,000 per kind or 20,000 ceremonies. It rechecks eligibility after a lock wait. It
gives up after 200 ms waiting for a row lock and leaves that kind for the next run.
A kind that fails is logged and later kinds still run, but the execution fails. Guards
and per-table triggers enforce eligibility even when the runner acts directly. It can
neither read token hashes nor extend expired rows. Sign-ins precede orphaned last uses
in separate kinds because account deletion locks last uses before sign-ins.

Invitation clearing makes one update per team, and audit pruning makes up to twenty batches of
1,000 entries per team. The runner reads only the columns needed to age and locate rows.
The database supplies the audit entry timestamp, which the writing roles cannot backdate.

Team purge remains for #734. The separate security ledger drain uses the sign-in identity. The audit outbox is
currently the only copy of team audit rows before their 180-day deletion. Use the
[runner alerts](#6-owner-alerts-for-scheduled-jobs) to diagnose missed executions.

### Database deploy failures

| Step or report | Response |
|---|---|
| `guard` repaired drift | Read the restricted build log, then rerun the workflow. If repeated, fix the rule or its input. |
| `guard` or `migrate` reports `53300` | Concurrent builds share the job login's one connection. Rerun after the other build finishes. |
| `migrate` hit a lock or deadlock | The migration is atomic. Rerun the workflow. |
| `migrate` rejected a file or the catalog | Read the named finding. Fix the rule or migration in a new commit and publish a new version for production. |
| Extra `cloudsqliamuser` | Remove the unexpected support reader through its bootstrap script, then rerun. |
| Candidate `/health` returned 503 | Inspect the Cloud Run candidate revision log. The service checks failed before traffic moved. |

A staging run that fails before `acceptance` has no new `staging-<commit>` mark for production.

## Sign-in and account operations

### Making a team

In the [master tool](#the-master-tool), open **Create a team**, enter the team and owner
details, and review and approve the action. The sign-in service sends the owner's invitation.

The registry, anchor, owner's person, owner's seven-day invitation and audit row are written
in one transaction. The command sends the invitation before commit. A send error rolls
the transaction back. If commit fails after a send, the mailed link opens nothing and the
command reports a message ID. Request and approve a new action to try again. Only the hash is
stored, so the same link cannot be sent again. The address is stored on the action and kept
out of the job's execution arguments. The owner's invitation counts against the environment's
day and the address's window. An existing account accepts with its own key.

On staging or at a desk, `make-team TEAM OWNER-NAME ADDRESS --test TEAM-ID TOKEN-HASH` makes a test team.
The caller chooses its id and the invitation's token, passes the token's SHA-256 in lower-case hex,
and builds the link itself. A team's `is_test` is set as it is made, an account's is copied from the
team whose invitation makes it, and neither changes. Triggers keep test users and test teams to each
other, support access and break-glass included. A test user's address is under `inferno.invalid`,
nobody else's is, and no mail goes there. Test teams' invitations are outside the day's count.

### Mail

Resend is send-only, in Tokyo. Send from `noreply@` on the environment's web origin host.
Mail is plain text with an `Auto-Submitted` header, and names stay in the body. Each
environment has a sending-only key restricted to its domain. The key stays in
`resend-api-key` in Secret Manager. OpenTofu declares the container only. Only the sign-in
service account gets a service grant. Programs receive the secret's name as
`MAIL_KEY_SECRET`, read its latest version on first use, and refresh after credential
refusal. Project Owner and pipeline permissions still cover secrets in that project.

Configure both sending domains in the same owner's Resend account, with tracking and
receiving off. At DNSimple add the signing TXT and the MX and SPF records at `send` that
Resend lists. Leave out the irreversible Forge CNAME. Production's domain must be verified
for staging's proof of sender restrictions. The temporary proof runs in staging only.

```bash
infra/bootstrap/mail_key.sh staging
infra/bootstrap/prove_mail.sh staging ADDRESS
```

`mail_key.sh` prompts without echoing the key, adds a version, and disables the earlier versions.
The proof first checks that reads are refused, then that production's sender is refused, then
that staging can send. It proves the current key restrictions. Production's secret slot can
exist before the switch, but its grant and any live proof depend on that switch.

The UTC daily quotas live in `cloud/SignIn/MailDay.cs`. Production has 40 recovery sends
(20 past an address's first link), five address changes with notices and 30 invitations
including break-glass mail. Staging has 10 (five), two with notices and six. Both environments
share Resend's 100-per-day and 3,000-per-month allowance. A refused send is not queued.

### Sign-in, invitation and recovery contracts

- The browser begins with a discoverable passkey ceremony. Active invitations are single
  use; an address with an account signs in with that account's key, and an address without
  one registers. Ceremonies are bound to their kind and the relevant link or account.
  Registration can race for an address, so the first acceptance creates the account and a
  later acceptance uses it. Origins and relying-party IDs come from deployment settings.
- A link's token stays in the fragment until the page uses it, so it is absent from
  the initial network request. Services keep hashes, never log raw tokens or proofs,
  and hold the registration or recovery refusal to the same externally visible response
  where revealing account existence would be unsafe.
- Joining checks age by stored birth date and UTC day. The minimum account age is 13.
  A member under 16 needs a guardian-consent invitation. Owning a team or accepting an
  owner's invitation requires 18. The service excludes the countries listed in
  `cloud/Data/Countries.cs`. Birth date and country are stored on the account and kept
  out of route responses and audit logs.
- Recovery proves control of the mailbox and a completed recovery replaces all keys and
  ends old sign-ins, passes, codes and earlier links. The recovery link expires in
  30 minutes and does not sign the user in. Recovery and address-change asks share an
  eight-request gate per instance, a three-second response floor and a 2.5-second work
  budget. Valid recovery asks use the same answer after the floor even on send failure.
  Recovery limits each address to three links in 24 hours.
- Address changes send a 30-minute confirmation to the new address and a notice to the
  old one. Confirmation requires an account pass made after the ask. It locks the account
  before other rows, ends all open recoveries and leaves existing sign-ins alone.
  Failure to send the old-address notice rolls the change back. A completed recovery
  also ends pending address changes.
- Account deletion requires the account's pass from a key touch within two minutes, the
  current address and the confirmation word. An account owning any team is refused.
  Deletion removes memberships, revokes pending invitations sent by the account, and
  removes credentials and dependent records. Team data, people and existing audit rows remain.

### The limit on anonymous begin

`cloud/SignIn/Begins.cs` allows a burst of 20 and refills at two a second per instance. Over
that rate, return `503 {"error":"busy"}` before reading the body or writing a ceremony.
Counters log at most once per minute, without caller information. This bucket is independent
of the recovery and address-change ask gate. Other ceremony routes require a valid link or pass.

With two instances the maximum is 14,440 starts per hour, including both bursts. A ceremony
lives five minutes and becomes due an hour after expiry. The [hourly sweep](#the-job-runner)
allows 20,000 such deletions per run. Under a sustained flood at the limit, roughly 30,000
ceremonies can accumulate between successful sweeps.

### Team lifecycle and support

A team marked for deletion has a 14-day UTC restore window. While it runs, the guard admits
only an existing support membership, read-only. The owner can restore or advance
`purge_after` with an account pass from a key touch within two minutes. Later movement
to `purging`, physical purge, ledger export and the UI action to mark a team are pending.

The team registry trigger bounds and audits mark transitions. Restore, purge-now and
invitation acceptance lock the registry row before the team's lock so the operations
cannot deadlock by taking those locks in reverse order. Invitation acceptance checks
that the team is still active. See `0010_team_deletion.sql` and `SignInDatabase.TeamDeletion.cs`.

### The Team page

The web app offers **Team** to owners, admins and engineers. The sign-in host's `/team` reads
the active team through the current browser sign-in. Each read checks current access.
Returning to the page preserves drafts only if the account, team, role and scope match.
**Show older activity** fetches up to 50 more audit entries for owners and admins.
A successful invitation refreshes the pending list and announces the result to screen readers.

Every change verifies a passkey on confirmation, matches the account to the view, and requests
a fresh pass for the same active team. The write validates authority again under the account
and team locks. If the session changes, the page returns to the app. If it expires, the page
offers sign-in to reopen Team. Membership removals end the member's access, including old team
passes and sign-ins. A later invitation creates a new membership, without reviving old access.
Ownership handover changes both roles in one transaction and writes audit rows. A scoped
membership and the scope of an invitation constrain access independently of its role.

When staging uploads are enabled, unscoped owners, admins and engineers can also manage **Upload helpers**.
The Windows uploader generates its credential locally. The Team page accepts the corresponding
43-character base64url SHA-256 approval digest in `/team#uploader=…` or as a pasted code.
The page clears the fragment on entry. It carries a pending approval through sign-in for at
most five minutes in the sign-in origin's tab storage, removes it on return and asks for a
device name and explicit confirmation.

Approval and revocation (`/api/members/device/approve` and `/api/members/device/revoke`)
require a team pass less than two minutes old and check current unscoped authority under the
members-page locks. The approval writes only the digest, a new device id, its team and the
approver's membership. Repeating a digest within a team cannot revive the grant. The read-only
`/api/view/devices` route returns active upload helpers of the current view's team by id, name,
created time and last contact time. It returns no digests. Explicit approval and revocation
write the team's audit outbox in the same transaction. Removing the approving membership ends
its upload helper access. The operator's recovery and deployment acceptance, provider-session
cancellation, and Windows release checks remain required before distribution.

Under **Inferno Racing support**, an owner or admin selects a staff member, a reason and
a duration (24 hours by default) and confirms the person, team and end time. The grant gives
read-only access. **End access** ends a team grant. Only Inferno Racing can end emergency
access granted by the operator. Removing a support person from the list ends their open
grants and break-glass access.

Use the [master tool](#the-master-tool) to list support staff and review and approve additions
or removals.

For abuse, security or a legal demand, open **Emergency support access** in the master tool.
Choose the team and a listed support person. For a grant, enter a reason of 10–500 characters
and a duration from one to 72 hours, then choose **Review grant**. To end access early, choose
**Review end of access**. Check the action details and choose **Approve action**. Opening access emails the
team's owner and admins. Both opening and ending leave an [operator log](#the-operators-log)
entry and a team audit row. The log contains IDs and times. The team's audit row records the
reason. A required send or log write that fails aborts the transaction.

### The support reader

The owner's IAM login can read one team's rows without either web service. Make the reader
using the bootstrap script and deploy to give the role. Exactly one login may have
Cloud SQL's `cloudsqliamuser` mark. With two marked logins, neither receives `support_role`
and the catalog refuses the release. Adding one between deploys normally causes a single
`guard` failure while it applies the expected settings. Rerun after seeing that repair.

```bash
infra/bootstrap/support_reader.sh make staging
infra/bootstrap/support_reader.sh sql staging
```

The script needs `cloud-sql-proxy` and `psql` on the path and uses the person's IAM sign-in.
Set `support_role`, call `guard.support_enter('<team>', '<the reason>')` in its own
**committed** transaction, then read. The 10–500 character reason is audited, and the entry
lasts an hour or until replaced by another entry. Reads are denied in the entry transaction
so the audit cannot be rolled back after reading. The reader has no writes and sees no
token hashes. End the login with `support_reader.sh remove staging`. A distinct time-limited
operator identity depends on #442.

### The web app's session

The app lives at the main site's home address (`/`). When identity is off, home shows the
public logo and name with no sign-in controls, and the identity API is absent. The main
site and sign-in site use different origins. The browser holds state and the PKCE
verifier in `sessionStorage`, and checks state before redeeming the code. Every browser API
route requires one matching `Origin` and `X-Inferno: 1` before reading the body. Responses are
private and no-store, with no cross-origin grants.

Hosting forwards `__session`. Other hosts on the domain can set a broader cookie, so the
server also requires a mark derived from the token and rejects duplicate cookies. Each tab
sends the mark it loaded with and reloads when it sees a new one. The server clears the
cookie for an ended session with a matching mark or for duplicate cookies. Missing or stale
marks must not clear a newer session. The server calls the configured sign-in host's
`/server/token` and `/server/revoke` with a ten-second limit, no cookies and no redirects.

### Browser uploads (#436, milestone 1)

The first transfer path ends at verified storage. The deployment pipeline gives the web and
sign-in services the staging raw bucket name as `INFERNO_RAW_BUCKET`. The upload and device
routes require staging, a database and a nonempty bucket setting.
The home page shows the transfer controls only when `/api/session/read` returns
`uploadsEnabled: true` for an unscoped owner, admin, engineer or driver. The session checks
above apply to all three browser paths. The browser never supplies a team or an object name.

1. POST `/api/upload/init` with the base name (`name`), byte count (`size`), lowercase hex
   `sha256` and modification time in Unix milliseconds (`modifiedMs`). The staging limits
   are 256 MiB per file and 50 GiB of stored or reserved bytes per team. Reservations expire
   after 24 hours. A matching stored file returns its id and stored status. Only the same
   uploader can resume a pending reservation. A matching deleted file returns
   `{"status":"deleted"}`. A purged digest returns `{"status":"purged"}` and opens no
   session until the member confirms re-import by repeating init with `"reimport":true`.
2. For an uploading response, keep the id and resumable URL in memory. Treat the URL as a
   credential. The browser probes Cloud Storage for the accepted byte range before sending
   chunks. A retry or a new selection of the same file can use the existing reservation.
   After a storage PUT returns 404, 410 or 499, commit still checks for a completed upload.
   Missing or mismatched bytes retire the reservation so the next attempt gets a new ID and URL.
3. POST `/api/upload/commit` with the id. The server streams the incoming generation to verify
   size and SHA-256, then copies that generation into the team's raw prefix with a create-only
   precondition. It rechecks authorization before marking the catalog row stored. Repeating
   the commit after a lost response returns the stored result. Stored does not mean parsed.
4. POST `/api/files/list` with `{"before":null}` for the newest files, or the previous
   response's `next` cursor for older files. The response lists visible files, with a null
   `next` when there are no more. The session advertises this capability as
   `filesEnabled: true` for every unscoped member, including viewers. Owners, admins and
   engineers can add `"deleted":true` to see files still within their restore window. Each
   of `/api/files/delete`, `/api/files/restore` and `/api/files/purge` takes only the
   file ID. The server checks the member's current permissions and team on every operation.
   Purge requires an owner or admin and the page asks for confirmation.

Staging activation follows the live checks described in [raw upload storage](#raw-upload-storage),
including the runtime identity's storage calls, the browser's cross-origin PUT, Range visibility
and server-requested length against Cloud Storage. The bucket retains incoming bytes through
the retry window under its incoming-only lifecycle rule. The hourly staging job cancels
attached browser sessions after expiry or loss of upload eligibility, sharing the 100-entry batch with device
sessions. Until the next run or provider expiry, the URL may still accept incoming bytes.
In staging, cancellation of an incomplete session and a subsequent PUT probe both returned
HTTP 499. Cancellation of a finished session returned HTTP 200. The server treats 200,
404, 410 and 499 as terminal cancellation responses. The browser and Windows uploader
treat PUT responses 404, 410 and 499 as dead sessions and check commit as above.
Retrying a failed or expired upload leaves the old URL in a closed reservation for
cleanup. Reconcile orphaned promotions, and verify usage limits, cancellation and recovery
before rollout.

### Reading Account and Team from an existing sign-in

The sign-in origin keeps the read-only view secret from the code response in local storage.
When opening Account or Team, the web app passes a browser proof in the fragment. The proof
is base64url of `SHA-256("inferno-view-browser-v1\n" || the ASCII mark)`. The receiving page
clears the fragment and keeps the proof in memory. The views take `view` and `binding` in
JSON, without the cookie or original mark.

The view activates when the PKCE code is redeemed and is bound to that browser sign-in.
Each read uses a read-only snapshot of the current session, membership and role. Revocation,
expiry, 30 days of inactivity or loss of active membership ends access. A read does not
extend the session. Invalid proofs or expired views return `400`; an ineligible Team or
audit role returns `403`. Sessions and codes without the view digests still work for
ordinary sign-in and web session use. The view API issues no pass and has no write routes.

| Route | Result |
|---|---|
| `POST /api/view/account` | Account ID, address, security events, keys, live memberships and owned teams eligible for restore |
| `POST /api/view/team` | Account ID, active team, current role and role-filtered team data |
| `POST /api/view/audit` | Audit entries for owners and admins, paginated by the nullable `before` cursor |

**Your account** (`/account` on the sign-in host) is available to any signed-in role.
A direct visit without an app session verifies a passkey, even for an account with no teams.
**Login history** shows the latest 50 security events. Account changes verify a passkey
for the same account. **Change email** opens a form whose **Cancel** button discards an
unsent address. The submission verifies the passkey and gives the same response for every
accepted request. For a new passkey, enter an optional name and select **Add key** to review it
in a non-modal popup. **Verify identity** closes the popup before asking for an existing key.
Select **Add key** again in the form to register the new key.
**Cancel** returns to the editable name and discards verification for this addition.
If the attempt returns no credential, **Try another device** opens the browser chooser
with device hints under the same server ceremony.

The customer app shares one verification flow for sign-in, joining with an existing account,
email confirmation, Account changes including deletion, and Team changes. It first uses the
browser's selected provider. If that prompt is dismissed or the provider cannot complete it,
**Try another device** opens the browser's chooser on a separate click, with hints for a security
key or phone. Destructive actions keep their purpose in the retry label. If the chooser cannot
complete verification, the original action lets the person try their selected provider again.
Leaving a draft discards its prepared verification and ignores its pending result.

A successful `/signed-in` callback returns to home and reopens Account or Team if sign-in
started there. Mailed invitations enter at `/invited` and continue at the sign-in host's
`/invitation`. The handoff requires the invitation, PKCE challenge and state, and holds
the fragment values in memory. An incomplete handoff asks the person to reopen the email. Recovery starts
at `/recover` and the mailed link opens `/recovery`. The address confirmation link opens
`/address`. Ordinary navigation, including **Back to app**, carries no tokens, code or pass.

### No service worker

Firebase Hosting applies its headers to successful responses, including proxied responses,
and does not set the headers on errors. CSP alone therefore cannot enforce absence of a
site-wide worker. A worker script needs a successful response. Every Hosting rule on both
sites sets `Service-Worker-Allowed: /no-service-worker/` so a script response cannot authorize
a worker scope covering the application's pages. This path hosts no application pages.
The full page policy applies to `/`, `/signed-in`, `/invited`, and script and style assets.
It still includes `worker-src 'none'`. Preserve both defenses
when changing `cloud/firebase.json`. A worker that was registered before the rule needs
separate cleanup in the browser.

After a staging deploy, check the headers on the main and sign-in sites:

```sh
for path in / /signed-in /invited /app.js /version /no-such-page; do
  curl -sS -o /dev/null -D - "https://staging.inferno.racing$path" |
    grep -iE '^(HTTP/|content-security-policy|service-worker-allowed|cache-control)'
done
```

The pinned record holds the browser and Hosting measurements.

## The ledger

`<project>-ledger` in Tokyo records committed security changes for replay (#435 C3).
Migration 0019 captures account deletion, credential removal (including recovery), address
changes, membership removal, role and ownership changes, support list changes and team
status transitions. Grants, invitation changes and ended operator outcome rows are also
captured. Triggers write the immutable event fields to `operator.security_ledger` in the
same transaction as the change, independently of whether storage can be reached. An action
attempt in the operator log and its committed security changes are separate records.

The sign-in transaction records whether it executed a critical statement, including
writes that return rows. The configured writer checks the ledger before committing,
even for a transaction declared ordinary. An unexpected event in an ordinary
transaction causes rollback. Ledger maintenance cannot execute critical writes.
A critical statement that changes no protected state produces no event and needs
no Osaka write.

The sign-in service and its commands record a complete operation (every event of one
PostgreSQL transaction) with a unique operation ID. With independent protection enabled,
they first create `security/<operation ID>/intent-<attempt ID>.json` directly in Osaka.
Only after Storage confirms that create may the transaction commit. A successful
PostgreSQL commit is followed by a direct matching create in Osaka at
`security/<operation ID>/committed-<attempt ID>.json`. Both carry identical version 2
JSON envelopes with `operationId` and the full `events` array. Each array member is
the version 1 event with `id`, `at`, `kind`, `accountId`, `teamId`, `targetId`,
`role`, `priorRole` and `state`, using nulls where fields do not apply. Events contain
no credential material, address, name, free text or session secret.

A committed operation also goes to Tokyo at
`source/<operation ID>/committed-<attempt ID>.json`. Tokyo's objects, including legacy
ones, travel to the Osaka archive prefix and cannot serve as direct independent intent or
confirmation evidence. Every create uses `ifGenerationMatch=0` and a fresh attempt ID;
a 412 or unconfirmed upload is insufficient for protection. Recovery matches complete
operations by ID and payload, including retries with different attempt IDs.

Production's `recovery_vault_enabled` is initially false. Staging and production with the
switch off commit locally and write Tokyo mirrors only. The sign-in service reports an
unconfigured independent copy in the `X-Inferno-Recovery-Protection` response header.
After independent provisioning, fence normal traffic, all old sign-in revisions and
operator commands before enabling the production switch. Deploy the intent-enforcing
code, and backfill historical ledger operations while the original source is frozen
against security changes. The explicit `security-ledger backfill` command reconstructs
all committed operations, including rows marked copied by an earlier writer, and writes
matching pairs in Osaka. Rows captured before the service assigned transaction IDs may
have one operation ID per event. These retrospective pairs are evidence of committed
history from the frozen source; they do not attest precommit protection before cutover. Establish
independent cutover coverage against the frozen source before reopening. A recovery
point predating the verified cutover cannot establish coverage after source loss.

Once enabled, a failed or unknown intent write rolls back the change and answers 503
`protection-not-applied`; this includes revocations (#433 ruling 114). A credential
or membership can remain usable during the vault outage. A committed change followed by
missing confirmation answers 503 `protection-incomplete`. An uncertain PostgreSQL
commit answers 503 `protection-unknown`; the user must verify the current state before
retrying. The service never confirms an unacknowledged commit. An intent alone provides
evidence of a possible change, independent of whether PostgreSQL committed it.

The hourly `security-ledger` job reads committed outbox rows and retries full operation
pairs, including an interrupted commit reply, missing confirmation or lost Storage
acknowledgement. The local copy markers are operational state, updated for the whole
operation together. Tokyo failures leave the source copy pending but permit later Osaka
confirmations; the retry job fails visibly while required copies remain incomplete.
Only confirmed independent coverage permits recovery to reopen unaffected rights.
Unmatched intents require conservative invalidation of their affected rights; a missing
or unverifiable cutover boundary keeps the whole service closed.

Objects are retained for 365 days, deleted by lifecycle at age 366 days and recoverable
during the seven-day soft-delete window. Retention must outlast every restorable database
copy. Both environments use unlocked policies. Locking is irreversible and the period can
only grow. Retained objects also block deletion of the bucket during an apply. The deploy
never empties it first.

## The operator's log

`<project>-operator-log` stores break-glass openings and endings and actions attempted
by `operator-action`. Entries contain IDs and times. The team audit row and job outcome
show what committed, since the separate object is written first. Failed ends get a new
attempt ID on retry. The sign-in service has object-create permission only, and uploads
use `ifGenerationMatch=0` so an entry already at that name cannot be overwritten.
With production's vault switch enabled, the same attempted entry is written directly
to the independent operator log as well. The vault's replication schedule also copies
source objects, including earlier attempts. A failed attempt write prevents granting
emergency access. Ending emergency access still requires the durable security ledger
intent when independent protection is enabled. If the attempted operator log write
fails and the security ledger operation commits, the command reports incomplete
operator-log protection. An operator log attempt alone does not establish commitment.

Objects are held 180 days and deleted the following day. Both environments use unlocked
policies, so the owner and pipeline can remove the protection. The project Owner retains
separate infrastructure privileges. The staging bootstrap fallback can execute commands
under those privileges without an IAP review. Direct break-glass keeps its notification and
audit requirements. Separation of the project Owner from the day-to-day operator belongs
to #442.

## Raw upload storage

`infra/modules/platform/raw.tf` provisions `<project>-raw` in Tokyo, only for staging with
identity on (#436 D1). The bucket uses uniform bucket-level access, enforced public access
prevention and no forced destruction. The server's custom
role `rawUpload` is granted on the raw bucket alone, with `storage.objects.create` and
`storage.objects.get`. It can stage bytes at `incoming/{team_id}/{upload_id}`, read a
specific generation and create and verify `t/{team_id}/raw/{sha256}`. Create-only generation
preconditions protect the destination, and overwriting also requires delete permission.
The server gets no list, update or delete access. The bucket has 14-day soft delete.
Its only lifecycle rule deletes objects under `incoming/` when they reach age two days,
after the 24-hour reservation window. The temporary bytes then follow the bucket's soft-delete
window. Originals under `t/{team_id}/raw/` have no lifecycle deletion. The independent
copy is a later step of #435.

The hourly job has a separate `rawCleanup` role with list and delete permissions
on this bucket. It expires at most 100 catalog files past their 14-day restore window and
scans at most 20 original objects and 20 stored catalog rows per run. A normal original is
eligible for orphan removal after 48 hours, well past the 24-hour reservation lifetime.
An explicitly purged hash is eligible at any age, when the rotating scan next reaches it.
The database rechecks stored rows,
deleted files within their restore period and live browser and device reservations for
the hash while holding the same team lock used for reservation and publication. The job
issues DELETE for the checked generation with a matching generation precondition and a
three-second deadline while it holds that lock. A provider failure or an ambiguous
response is reported and retried on a later scan. If a request times out after reaching
storage, a delayed delete of that generation could race reuse by a new reservation.
An exact-name metadata listing checks stored rows and reports missing originals (team and file IDs) and fails the execution
for operator attention. The database holds both scan positions across runs. Each pass
returns to the beginning after its last page, including when individual objects fail.
Malformed object names or metadata are counted and left alone. Logs contain counts and
object identities, and no session URLs, provider response bodies or access tokens.

The bucket CORS configuration lists only `https://staging.inferno.racing`, method `PUT`,
and `Content-Type`, `Content-Range` and `Range` headers. The JSON API used by the server and
browser accepts cross-origin requests independently of the bucket configuration. The server
supplies the configured origin when opening a resumable session. IAM, application authorization
and session URL secrecy protect the upload. Staging activation requires a live test of the
browser's cross-origin PUT and readable `Range`. See [Cloud Storage CORS behavior](https://docs.cloud.google.com/storage/docs/cross-origin).

The staging organization policy restricts IAM members to its organization. Cloud Storage's
[usage and storage logs](https://docs.cloud.google.com/storage/docs/access-logs) require an
external Google group with write access to the log bucket. #941 tracks the compatible
access logging setup, including 30-day retention (#433, ruling 33) and break-glass access
to log contents, which can include sensitive request URIs. The pipeline and project Owner
retain their infrastructure privileges.

The staging and production plan tests cover these resources and both permission sets.
Before enabling staging uploads, verify that the server can create, verify and promote a
test object, test the real browser PUT and its readable Range header, and check cancellation
of unfinished and finished sessions. Merge the staging activation change once those live
checks pass. In raw.tf, `local.raw_upload_settings` sets `INFERNO_RAW_BUCKET` to the raw bucket
name. The pipeline distributes this setting to the web and sign-in revisions. After enabling
staging, interrupt and resume a real XRK, retry a lost commit, and submit it from two accounts.
Verify one stored original, delete, restore and purge it, then check the next hourly run.
Production currently plans no raw bucket, role, grant or upload setting.
Before enabling production uploads, resolve access logging (#941) and read back the bucket
permissions, including inherited grants and the legacy Cloud Build account (#602). Verify
that the server cannot list, overwrite or delete objects. Also resolve cancellation fairness
(#943) and account for retained incoming bytes (#944). Whole-team purge (#734) must remove
the team’s storage objects as well as its database rows.

## The master tool

The `master` Cloud Run service uses IAP directly on the service's `run.app` address.
The managed client restricts access to the project's Organization. Cloud Run's invoker
check stays on with the IAP agent as invoker. The service checks IAP's signed assertion
against the environment's configured audience before serving pages, APIs or pipeline checks.
It uses its own database account and the separate `operator` schema.

The service-specific IAP grant (`roles/iap.httpsResourceAccessor`) gives a Google account
full operator access, including emergency support. Grant it only to trusted operators. The
project Owner also needs this grant to use the tool. Use `ask` to keep the address out of
shell history.

```bash
infra/bootstrap/master_access.sh grant staging ask
infra/bootstrap/master_access.sh revoke staging ask
infra/bootstrap/master_access.sh grant production ask
infra/bootstrap/master_access.sh revoke production ask
```

Open the master's `run.app` address and sign in to Google through IAP. The application
session lasts ten minutes and is bound to the Google subject in IAP's signed assertion.
Every operator request requires the matching IAP identity. Legacy master keys and sessions
cannot grant live access. Signing out ends the application session. Revoke the IAP grant
to prevent further operator requests once the IAM change takes effect.

The pipeline first checks that IAP refuses an unauthenticated request, then signs a JWT with
the pipeline identity for the candidate's address and uses it for its check. A bare Cloud
Run 403 is insufficient proof of IAP. The token stays in a private file. Keep the pipeline's
OAuth client out of Workspace domain-wide delegation. Its self-signing right is needed for
IAP and would otherwise allow impersonation within the domain.

If grants have not propagated, rerun the workflow. If `infra`, `check` or `settled` fails
because of configuration, fix or revert the change through the pipeline. Candidate revisions
get traffic only after the service checks pass.

### The operator's actions

The master tool can ask for team creation, support-list addition or removal, or break-glass
opening or ending. The operator reviews the action details and explicitly approves within
five minutes of requesting the review, using the same live IAP-bound session. The service
then starts `operator-action`, which validates the request, takes the approved action once
and records the result. The job accepts no arguments or overrides and takes at most 20 actions
per execution. It claims the oldest eligible approval separately from execution and outcome
recording. An approved action remains eligible to start for one hour after approval, even
if the operator's IAP grant is subsequently revoked. If the job fails to start, use
**Retry job** within that hour. An action already claimed is never run again, even if the
job stops before recording the outcome.
A claim with no outcome still appears running. Inspect the job log before taking any
further action. The action cannot start its command before the immutable log entry.

The tool can request and approve actions and start only this job. The sign-in service job
takes approved actions and records outcomes. The job runner prunes records with
`guard.operator_forget()`. Action addresses are removed a day after approval or review expiry.
Unapproved actions are deleted 180 days after the review expires, other actions 180 days
after the latest of approval, claim or completion, and sessions 180 days after expiry.

A compromised master service can approve actions itself (#694). The command enforces
the action types and their argument rules. The immutable entry carries the operator and
session IDs, the IAP approval method, the action's other IDs, times, kind and outcome at claim.
It excludes names, reasons and addresses.

## Where things are

| Location | Responsibility |
|---|---|
| `cloud/deploy/{staging,production}.yaml` | Pipeline order and timeouts |
| `cloud/deploy/steps/` | Steps shared by the two environments |
| `cloud/deploy/github/` | GitHub gate, release lookup, deploy monitoring and compatibility gates |
| `cloud/deploy/tests/` | Deploy steps and PR gates exercised with stand-ins |
| `cloud/firebase.json` | Pages, rewrites and headers for each Hosting site |
| `infra/modules/platform/` | Resources applied inside each project |
| `infra/envs/{staging,production}/` | Environment settings, separate state and switch tests |
| `infra/bootstrap/` | Owner-run bootstrap and operating scripts |
| `.github/workflows/build-cloud.yml` | Builds, tests and compatibility gates without a Google Cloud identity |
| `.github/workflows/cloud-deploy-*.yml` | Requests and monitors releases |

## How a release runs

1. A GitHub workflow gets a short-lived credential through federation. The allowed workflow,
   branch or version tag is part of the identity condition. It can publish to
   `deploy-requests` and read build state. It supplies the commit, run key and production
   version tag where applicable.
2. `infra/bootstrap/frame.yaml` validates the fields, confirms the commit is on master
   and checks the version tag in production. It fetches anonymously and starts the
   pipeline defined at that commit. It is the only part of a run external to the commit.
3. The pipeline runs the following steps.
   1. `fetch` retrieves the commit and `order` stops superseded runs before they change anything.
   2. `infra` applies OpenTofu and writes the environment outputs for the later steps.
   3. Staging's `image` builds the commit's one image. Production's `resolve` takes the one
      previously marked by staging. There is no production rebuild.
   4. `guard` and `migrate` run if the database exists.
   5. `deploy` creates candidate revisions without traffic. `check` verifies each commit,
      service identity and database health, through IAP when applicable. `traffic` moves
      traffic after every check passes.
   6. `commands` and `scheduled` set the jobs' image and command. They start no jobs.
      `hosting` publishes the sites and checks each page title at its extensionless route,
      and each site's backing service. `settled` requires a second OpenTofu plan to be clean.
   7. Staging's `rehearse` runs guard and all migrations from empty in a temporary database
      on the same instance. Roles are instance-wide, so rehearsal covers the database objects,
      not creation of all roles from scratch. The database name is unique to the run. The
      step cleans it up and can remove old rehearsal databases after the staging timeout.
   8. Staging's `mark` tags the image `staging-<commit>` only after all these steps pass.
   9. Staging's `acceptance` runs [the test tool](#the-test-tool). Its failure is reported like any
      other step's, and the image stays marked.
4. GitHub reads the status and failing step, never the build log. A failed run opens or
   updates the environment's deploy issue. The next passing run closes it.

Build logs stay in the project. The Cloud Build console shows the triggering frame and pipeline
builds and the links to execution logs. Never copy build output to GitHub Actions or an issue.

## Made once by hand

The owner authorizes project creation and changes that the pipeline cannot make for itself.
Staging comes first. Extant projects keep their IDs.

### 1. The projects and their pipelines

Under the owner's login, find the organization and billing account using
`gcloud organizations list` and `gcloud billing accounts list`. Keep the IDs and
the script's output out of the repository.

```bash
infra/bootstrap/bootstrap.sh staging --organization ORG_ID --billing-account BILLING_ID
```

Use `production` for the second project. The script enables initial APIs and creates the
state bucket, pipeline identity, GitHub federation, topic, trigger and budget alert
(¥5,000 staging and ¥3,000 production per month). It prints the Organization policies
in effect. `infra/bootstrap/policies.sh staging` independently shows those policies
without changing them. A policy that could not be read is not known to be unset.

Rerun bootstrap after changing the frame or bootstrap script, or renaming a deploy workflow.

### 1a. The first run, started by hand

Publish the normal request with a commit already on master, under the owner's login.

```bash
gcloud pubsub topics publish deploy-requests --project inferno-racing-staging \
  --message '{"commit": "FULL_COMMIT_ID_ON_MASTER", "tag": "", "run": "1-1"}'
```

Once both the frame and pipeline finish successfully, enable staged deploys in the repository.

```bash
gh variable set CLOUD_STAGING_PROJECT_NUMBER --body NUMBER -R m3rlin45/motorsports_data_notebook
```

The variable enables a deploy on subsequent merges whose workflows pass. Production's
first run is a release, as in [step 2a](#2a-productions-first-release-and-every-release-after).

### 1b. The old Cloud Build account keeps one right

The trigger starts builds under the legacy Cloud Build account, while the pipeline runs
under its own identity. Bootstrap replaces the broad builder role with the project's
`triggerStarts` custom role, holding only `cloudbuild.builds.create`. It grants and
verifies the narrow role before removing an unconditional broad grant. Conditional grants
are reported and left in place. This role is bootstrap-managed so applying OpenTofu cannot
remove the right the next trigger needs to start.

```bash
infra/bootstrap/trigger_rights.sh make staging
infra/bootstrap/trigger_rights.sh check staging
```

Use the owner's login for production checks. `check` requires only the unconditional,
GA `triggerStarts` role on the project's policy. Bucket, service-account and inherited
grants fall outside that inspection. Recheck before the production switch and after a
Cloud Build or API change.

To verify after a change, wait for a quiet staging window and publish a request as in
[step 1a](#1a-the-first-run-started-by-hand). If the frame does not appear, give
IAM propagation five minutes and publish again. If it still fails to start, the owner
can restore the previous builder grant using the command the script printed.

### 2. After production's project exists

Add production's Cloud Run service agent and pipeline account to `image_readers`
in `infra/envs/staging/main.tf`. The production bootstrap prints the service agent.
Merge and deploy the change in staging before production's first release.

### 2a. Production's first release, and every release after

```bash
gh variable set CLOUD_PRODUCTION_PROJECT_NUMBER --body NUMBER -R m3rlin45/motorsports_data_notebook
```

Before publishing a release, verify staging marked the commit. Release the tip of
a successfully built merge. A skipped or failed staging run leaves no image to resolve.

```bash
gcloud artifacts docker images describe \
  asia-northeast1-docker.pkg.dev/inferno-racing-staging/images/server:staging-FULL_COMMIT_ID
```

For a transient failure, rerun the same workflow. For a code failure, publish a new
version after the fix reaches staging. The staging pipeline has a 40-minute timeout and
production has 60 minutes. The deploy workflow waits ten minutes longer.

If Cloud Build times out during `tofu apply`, check the build is stopped. It may leave
both a state lock and partially created resources outside the state. Rerunning the
workflow cannot repair that. The owner reconciles the state with `tofu force-unlock`
and `tofu import` as needed before restarting the workflow (#644).

### 3. Release tags

A separate ruleset protects `v*` tags against deletion and modification, with no bypasses.
Master's ruleset does not cover tags. The owner sets the rule once.

```bash
gh api -X POST repos/m3rlin45/motorsports_data_notebook/rulesets --input - <<'JSON'
{
  "name": "protect release tags",
  "target": "tag",
  "enforcement": "active",
  "conditions": { "ref_name": { "include": ["refs/tags/v*"], "exclude": [] } },
  "rules": [{ "type": "deletion" }, { "type": "non_fast_forward" }, { "type": "update" }]
}
JSON
```

### 4. The domain

The owner makes DNS changes at DNSimple. Set `hosting_domains` or `sign_in_domains` in the
relevant environment first. After the deploy, list required records with
`infra/bootstrap/dns_records.sh staging` or `production`. Check the deployed `/version`
over IPv4 and IPv6. The sign-in domain is the passkey relying-party ID and stays fixed
once credentials exist.

For the production apex, keep the DNSimple ALIAS and change its target in a single
edit. It points at `inferno-racing-prod.web.app`, and `www` redirects to the apex.
Publish Hosting's ownership and ACME TXT records before pointing traffic at the new
target. Restore the prior target for a DNS rollback. The ALIAS cannot coexist with
A or AAAA at that name. For mail DNS, see [Mail](#mail).

### 5. Spend limits

The budget alert reports spend. Configure the separate monthly Cloud Run spend cap on the
billing account with the amounts in `infra/spend_caps.json`.

```bash
infra/bootstrap/spend_cap.sh set   staging --billing-account BILLING_ID
infra/bootstrap/spend_cap.sh check staging --billing-account BILLING_ID
```

`check` fails if the cap differs or is unarmed. At its limit, Cloud Run refuses new
requests. Lifting the cap by hand does not arm it again that month unless its amount
is raised, and service recovery can take up to an hour.

The daily Firebase Hosting switch disables every site in the project at 10 GB in
aggregate. Cloud Run's direct addresses stay up. Detection and action lag traffic
because the metric arrives in batches. The workflow tries every site, and reports a
failure if one could not be disabled. Deploys refuse to release Hosting while any site
is disabled. When the cause is gone, the owner restores the sites.

```bash
infra/bootstrap/hosting_on.sh staging
```

While the alert's last-day sum exceeds the threshold, another flood will not trigger
a new incident. Restore only after the traffic stops. To test in staging with approval,
lower `hosting_off_switch_bytes_per_day`, deploy, cross the threshold, restore the sites
and then restore the threshold.

### 6. Owner alerts for scheduled jobs

`infra/modules/platform/runner_alert.tf` monitors completed executions. In production,
`infra/modules/platform/ledger_alert.tf` also watches the hourly security ledger drain.

| Alert | Opens | Closes |
|---|---|---|
| The job runner failed | First failed execution | Two to three hours after the last failure |
| The job runner has not run | No finished execution for 3½ hours | Next finished execution |
| The production ledger drain failed | First failed execution | Two to three hours after the last failure |
| The production ledger drain has not run | No finished execution for 3½ hours | Next finished execution |

The alerts mail once on opening. The absence alert needs a point after creation or
modification of the alert and does not see a deleted job. `check` verifies the
last finish separately. The owner's email channel is created outside OpenTofu state,
and alert definitions ignore channel membership.

```bash
infra/bootstrap/owner_alerts.sh make   staging
infra/bootstrap/owner_alerts.sh check  staging
infra/bootstrap/owner_alerts.sh remove staging
```

`make` prompts for the address and does not echo it, creates or updates the channel
labelled `mails=owner`, and preserves other channels. `check` checks alert, channel and
job health without reading the configured address. After applying a change to
`runner_alert.tf` or `ledger_alert.tf`, run `make` and `check` again. In production,
run `infra/bootstrap/owner_alerts.sh make production` after applying the policies and
`infra/bootstrap/owner_alerts.sh check production` after the first completed drain.
The production switch must be on for
its job and alerts to exist.

With the owner's approval, test staging failure mail by asking the job to run an
invalid command, which exits before database access.

```bash
gcloud run jobs execute jobs --region=asia-northeast1 --args=jobs/InfernoCloud.Jobs.dll,try-the-alert
```

After that incident closes, test absence mail by pausing `jobs-hourly`. Resume it after
the alert and verify the next execution. An apply does not resume the scheduler.

```bash
gcloud scheduler jobs pause jobs-hourly --location=asia-northeast1
gcloud scheduler jobs resume jobs-hourly --location=asia-northeast1
```

## Rules for changes

- Keep keys, tokens, passwords, account IDs, addresses and build-log contents out of the
  repository. Store only the mail key in Secret Manager. Use federation and runtime IAM
  identities instead of service-account keys.
- OpenTofu owns project resources except those made and managed by bootstrap. Grant
  IAM a member at a time so the apply cannot replace the policy it depends on. An
  infra change applies on merge in staging and on release in production.
- Deploy owns a service revision's image, command, environment and database socket
  settings and its traffic. OpenTofu ignores these attributes so it cannot undo a deploy
  or rollback. A job has no revisions and takes its settings from OpenTofu.
- Add a service or site in one commit with its switched resource and output, image
  program and `command_of` mapping, and its Hosting rule if applicable. Verify
  `settled` finds no second-plan change.
- Keep database changes in numbered migrations and rules. Update the snapshots
  with migrations and statements and supply additive gate evidence with the relevant
  migration. Preserve the roles script, catalog and statement checks.
- Keep the frame limited to validation and handoff. Pipeline changes belong in
  `cloud/deploy/` at the commit being deployed.
- Deploy and recover through the pipelines. Owner-run project setup and exceptional
  recovery are described in [Made once by hand](#made-once-by-hand).

## Checks without Google Cloud

`just cloud-test` runs CI's shards side by side, each on a PostgreSQL of its own that uses no port,
and `just cloud-snapshot` starts one the same way. `just cloud-run-signin`'s PostgreSQL listens on
`127.0.0.1:24518` by default. If that port is taken, for example by another
worktree, set `INFERNO_TEST_POSTGRES_PORT` to an unused one below 32768, the same for
`cloud-run-signin`, `cloud-run` and `cloud-local-make-team`.

```bash
just cloud-test           # The services' tests
just cloud-recovery-e2e   # Run the recovery checks
just cloud-snapshot       # Regenerate schema and statements under cloud/Snapshot/
just cloud-infra-check    # OpenTofu plans, shell checks and deploy tests
```

## Windows uploader (#436, milestone 2)

Start in staging. The [Windows app](../uploader/README.md) uses the same upload endpoints,
storage verifier and original namespace as the browser. For a device, the staging server
also maps `POST /api/upload/device` with an empty JSON object. Its bearer token is the
base64url encoding of a random 32-byte secret. Contact returns only the grant ID and the
team's ID and display name. Both upload calls require the same token and the approved
grant ID in `X-Inferno-Device`. Only these three endpoints accept the device credentials.
A device must omit browser session headers, cookies and Origin. A browser request with
mixed credentials is refused. File history remains browser-only.

A device can retry its own reservation. A matching original uploaded by anyone else still
requires the device to send its bytes. The server checks the device at reservation, when
attaching storage, before verification and at catalog publication. A dead storage session is committed for
verification just as in the browser. A retired device reservation retains its session URL
for cancellation and stops counting toward quota. A 401 pauses the helper.
The hourly staging job asks the guard for up to 100 inactive device and browser sessions
in total, issues a bounded DELETE to each validated storage URL and acknowledges successful
cancellations. An inactive reservation with no attached URL is released without a provider
call.
The session URL itself authorizes cancellation. A provider
failure leaves that entry for another attempt. Revocation prevents commits immediately,
although a storage URL can still accept incoming bytes until cancellation or provider expiry.

## The test tool

`cloud/TestTool` acts as test users on staging: `just cloud-test-tool new-team NAME`,
`sign-in ADDRESS` or `acceptance`. It starts the `make-team` job with `--test`, as gcloud's account
or the build's, then uses the product's own routes with a software passkey. Each user is kept in
their own file under `~/.local/share/inferno/`. With `--local` first, each does the same against
`just cloud-run-signin` and `just cloud-run`, both running, without gcloud; files go in `local/` there.
For browser uploads at a desk and `--local acceptance`, also run `uploader/Testbench/start.sh`.
The Debug web server creates its bucket and forwards the page's resumable PUTs to Testbench on
loopback through `/local-storage`, with the validated session URL in a header outside URL logs.
This run proves nothing of Google Cloud, such as IAM or storage's CORS answers.

The acceptance run makes two teams, uploads a file from the page in a headless Chrome and one
with the uploader's transport, and checks that the second team reaches neither. After a failure
too, it purges the files and revokes the uploader. The empty teams stay with their owners until a
route marks a team for deletion (#980, #731). It does not prove real mail, a real authenticator,
the sign-up page in a browser, or the Windows uploader above its transport. With
`INFERNO_TEST_CHROME=PATH`, `just cloud-test` uses that Chrome in place of a stand-in.

## Desktop upload integration test

The optional [uploader test](../uploader/README.md#storage-testbench) uses a local PostgreSQL cluster
and Google Storage Testbench. Only the test build with `UploaderTestbench=true` references
the desktop client. Service binaries and ordinary test runs have no dependency on the emulator.

## Local recovery tests

`just cloud-recovery-e2e` requires the .NET 11 SDK and PostgreSQL 18. It starts
a separate temporary PostgreSQL cluster on loopback, using port 54528 by default.
Set `INFERNO_TEST_POSTGRES_PORT` to choose a free port. The recipe overrides an
inherited test database connection and removes the temporary cluster on exit.
It checks the classification of application writes against the security policy
and the actual database grants. It also verifies that PostgreSQL triggers capture
each declared security event and ignore ordinary writes and unchanged values.
The sign-in and web APIs run against two teams. A loopback Storage emulator
receives the production writer’s uploads. The test checks membership removal
when the vault refuses the intent, accepts both writes or loses the confirmation.
The [recovery rehearsal](../cloud/Recovery/README.md#local-rehearsal) drops
the private primary, replays the independent inventory twice against a copy
and verifies access through both restored APIs.
The same checks run in Build Cloud Server on
PRs and on master. No cloud credentials or staging resources are needed.

## Independent production recovery vault

The [vault runbook](envs/vault/README.md) and [staging checklist](envs/staging-vault/README.md)
describe the shared Osaka backup and monitoring module (#435). Run
`just cloud-infra-check` locally before the rollout. Complete the staging project,
state, role and channel setup before merging the staging activation in #917. Each staging
deployment looks up the owner channel, applies the staging vault, applies the staging
platform and requires clean repeat plans for both. The
production vault has its own state, billing and independently reachable mailbox.
The production vault root is applied manually under the dormant
account and has no pipeline identity.
For the security coverage checks and replay, see [offline recovery](../cloud/Recovery/README.md).
