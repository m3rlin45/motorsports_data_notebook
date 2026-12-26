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

The chiseled runtime gets the IANA time zone database from the SDK image so race planning
can validate venue time zones. The image check reads the Tokyo and New York zone files
from the running server container and verifies their TZif headers.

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
| `worker@…` | `worker_role`, the import functions alone, no table rights | 2 |
| [Support reader](#the-support-reader) | `support_role`, read-only entry to one team | 1 |

These are ceilings. `ConnectionBudget.cs` deliberately overcommits staging, with 24 available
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

### Cars and race planning (#438)

The web server mounts `POST /api/race/read` and `POST /api/race/write` with the
session, origin, page mark and no-store checks. Read takes `{}` and returns
the current team and person, membership ID, role and the authorized snapshot.
The sign-in host manages membership, role and the scoped flag. Only owners
and admins get the membership list and may replace a scoped member's rules.
Empty rules grant nothing. A stint must match one live row on all its populated
columns. The server projects the session and event through matching stints,
including just the referenced cars and drivers. It checks the old assignment
and the proposed assignment on a move. An expired rule ceases to grant access
even when no race edit has happened.

An unscoped engineer, admin or owner can register cars and plan an event.
Car names and identifying details can repeat. Retirement and reactivation
require an admin or owner. Retirement preserves the car ID on historic and
planned stints. A marked event hides its sessions and stints. A marked session
hides its stints. An admin or owner may restore the marked parent for 14 days,
preserving each child's own mark. Remove an active driver's membership on the
sign-in host first. Individual removal marks the team person, distinct from
leaving, which keeps the team record. Purge and recovery are separate job
steps. Plan fixtures in `cloud/Tests/RaceTests.cs` exercise the hierarchy
`team → event → session → stint` with optional car and driver references.

**Plans and goals** sits above the stints. When adding or editing a session,
describe the runs, changes to try and what to measure in one optional field.
The app bundles Lexical for offline editing and stores bold text, italics,
bulleted lists and numbered lists as Markdown in `plans`. Use **Session notes and conditions**
for observations from the session. Saving a note leaves the plan intact.

The plan follows session visibility and edit permissions and shares the
session's version check, offline queue and restore window. An edit from an
older client that omits `plans` preserves it. An explicit blank or null clears
it. The plan stays out of the BigQuery export.

Writes carry the original team, person and membership IDs, a random operation
UUID, kind, subject UUID, expected row version (zero for create) and data.
Race writes allow up to 512 KiB for a complete operation. The guard selects
the team and the server checks all three original IDs before accepting an edit.
The anchor lock serializes reads, receipt lookup, version comparison and writes
inside a single request transaction. A successful write advances
`team.team.data_version` and records client time, optional clock offset, server
time, author and subject in `team.race_receipt`. The receipt keeps this metadata
off the editable car form. Replays need the same membership, payload and access.
A stale version records a conflict receipt without advancing the data version.
Resolving it requires a new operation ID and the version the member reviewed.

### Raw upload catalog

`team.raw_file` records an original by its team's SHA-256 and retains the name, original
modification time, size, uploader and reservation and storage times. Two people can reserve the
same file independently. The first verified commit closes the other browser reservations for
that hash in the team. A pending reservation lasts 24 hours. The web server locks the team's
anchor while admitting an upload. Browser and device admissions count each stored original,
live reservation and retained incoming upload once against the team's quota. A parser
rejection releases the original's charge after the 24-hour quarantine.
Only the uploader receives a pending resumable session. Scoped members and viewers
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
job purges expired entries. Purge releases the original's quota and leaves the team digest
to block automatic resends (HTTP 410). It retires open transfers for cancellation and
forgets device receipts.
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
The browser role can read only the device upload's team, size, state, expiry and retention deadline.

After expiry a retry gets a new incoming object ID. An attached session stays charged until
cleanup checks for [retained incoming bytes](#raw-upload-storage), even if the grant has
been revoked or deleted. An expired reservation that never received a URL costs nothing.
The system role lists at most 100 cleanup candidates a run, browser and device reservations
together, never tried first, then least recently tried. Each reservation listed is stamped with
the attempt (`cancel_tried_at`), so one that keeps failing moves behind the others and cannot
hold back another team.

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

The gate refuses duplicate lines, symlinks and wrongly named migration files. It refuses an unused
line only in a migration that is new to every base: a merged file cannot be edited.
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

The runner has no team/account purge or replay ledger writer yet. The audit outbox is
currently the only copy of team audit rows before their 180-day deletion. Use the
[runner alerts](#6-the-owners-mail-when-the-job-runner-stops) to diagnose missed executions.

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

With `MEMBER-ADDRESS MEMBER-HASH` after the token's hash, the same transaction writes a second person
and their invitation, with an operator's audit row and no mail. The role is always engineer and the
owner's person is the inviter. The address and hash follow the owner's rules and differ from the
owner's. The owner accepts first: the database refuses a team that has members and no owner.
Nothing else makes an invitation whose link the caller builds: `members/invite` takes no hash.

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

In **Team**, owners, admins and engineers can open **Manage membership**. The sign-in host's `/team` reads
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

### What each customer route accepts

Every customer route of the web server and the sign-in host carries a `CustomerRoute` mark where
it is mapped (`cloud/Service/ApiRoutes.cs`): the credential forms it accepts, and whether it has a
command, is for the browser alone (with one of four reasons), or has no command yet (with the
issue that will give it one). `cloud/Tests/CustomerRoutesTests.cs` pins the three lists, and also
fails when a page, the race desk's sources included, calls a path its service does not map. The
mark admits nobody: the checks above and the route's own reading of the credential do.
`/api/upload/device` is the uploader's alone. The master tool's routes carry no such mark.

### Browser uploads (#436, milestone 1)

The first transfer path ends at verified storage. The deployment pipeline gives the web and
sign-in services the staging raw bucket name as `INFERNO_RAW_BUCKET`. The upload and device
routes require staging, a database and a nonempty bucket setting.
The home page shows the transfer controls only when `/api/session/read` returns
`uploadsEnabled: true` for an unscoped owner, admin, engineer or driver. The session checks
above apply to all three browser paths. The browser never supplies a team or an object name.

1. POST `/api/upload/init` with the base name (`name`), byte count (`size`), lowercase hex
   `sha256` and modification time in Unix milliseconds (`modifiedMs`). The upload limits
   are 256 MiB per file and 50 GiB of stored, reserved or retained bytes per team. Reservations expire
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
the retry window under its incoming-only lifecycle rule. The hourly job cancels
attached browser sessions after expiry or loss of upload eligibility, sharing the 100-entry batch with device
sessions, least recently tried first. Until the next run or provider expiry, the URL may
still accept incoming bytes.
In staging, cancellation of an incomplete session and a subsequent PUT probe both returned
HTTP 499. Cancellation of a finished session returned HTTP 200. The server treats 200,
404, 410 and 499 as terminal cancellation responses. The browser and Windows uploader
treat PUT responses 404, 410 and 499 as dead sessions and check commit as above.
If commit finds no object, the server cancels the session and checks again in case the final
PUT completed during cancellation. Confirmed absence frees space immediately for a retry.
Mismatched bytes and expired sessions with a URL stay charged pending hourly cleanup.
Reconcile orphaned promotions and verify usage limits, cancellation and recovery before rollout.

### Reading Account, Login history and Team from an existing sign-in

The sign-in origin keeps the read-only view secret from the code response in local storage.
When opening Account or Team, the web app passes a browser proof in the fragment, and those
pages pass it to each other and to Login history. The proof is base64url of
`SHA-256("inferno-view-browser-v1\n" || the ASCII mark)`. The receiving page clears the
fragment and keeps the proof in memory. The views take `view` and `binding` in JSON, without
the cookie or original mark.

The view activates when the PKCE code is redeemed and is bound to that browser sign-in.
Each read uses a read-only snapshot of the current session, membership and role. Revocation,
expiry, 30 days of inactivity or loss of active membership ends access. A read does not
extend the session. Invalid proofs or expired views return `400`; an ineligible Team or
audit role returns `403`. Sessions and codes without the view digests still work for
ordinary sign-in and web session use. The view API issues no pass and has no write routes.

| Route | Result |
|---|---|
| `POST /api/view/account` | Account ID, address, latest security events, keys, live memberships and owned teams eligible for restore |
| `POST /api/view/events` | The account's security events, paginated by the nullable `before` cursor, the ID of one of its own |
| `POST /api/view/team` | Account ID, active team, current role and role-filtered team data |
| `POST /api/view/audit` | Audit entries for owners and admins, paginated by the nullable `before` cursor |

**Your account** (`/account` on the sign-in host) is available to any signed-in role.
A direct visit without an app session verifies a passkey, even for an account with no teams.
It shows the latest 5 security events. When there are more, **See more** opens **Login
history** (`/login-history`), which lists them all, 50 at a time. That page opens the way
Account does: with the browser view when Account had one, otherwise after its own passkey
check, reading with the new pass at `POST /api/account/events`. No pass goes from one page to
the other. Events are ordered by time and then ID, so entries of one time are neither skipped
nor repeated, and a cursor that is not the account's own returns an empty page.

Account changes verify a passkey for the same account. **Change email** opens a form whose
**Cancel** button discards an unsent address. The submission verifies the passkey and gives
the same response for every accepted request. For a new passkey, enter an optional name and
select **Add key**, which checks an existing key in the popup below and then opens the prompt
that registers the new key. If registration returns no credential, or the browser refuses the
prompt without a new click, the form offers **Try again** with the same provider and
**Use another device**, which opens the browser chooser with device hints. Both use the same
verification and server ceremony. **Cancel** in the form then returns to the editable name and
discards the verification.

The customer app shares one verification flow for sign-in, joining with an existing account,
email confirmation, Account changes including deletion, and Team changes. Buttons name the plain
action. The click opens the popup **Checking your identity for security**, which names the action,
and in the same click asks the browser's selected provider for the passkey. Once it is verified,
the popup shows a check mark while the action runs, then closes. If the prompt is dismissed or the
provider cannot complete it, the popup stays and offers **Try again** with the same provider,
**Use another device**, which opens the browser's chooser with hints for a security key or phone,
and **Cancel**. **Cancel** or Escape leaves the action undone and ignores a late credential. Neither
is available once the action is sent. A refusal by the service closes the popup and shows on the page.
Leaving a draft closes the popup, discards its prepared verification and ignores its pending result.

**Sign in** on Home needs no second click: the sign-in host's page opens the popup and asks for the
passkey by itself when its first ceremony is ready. It does so once per page load, and only with a
valid request from the app and while the page is visible and focused. After a cancel, a refusal, an
error or a renewed ceremony, and when the browser's history brings the page back, the person
selects **Try again** or **Sign in**. A browser that refuses a prompt without a click leaves the
popup with the same choices.

The popup is not modal and its shading takes no clicks, because password managers draw their own
controls inside the page. Don't move it to the top layer (`showModal` or a popover), which covers
those controls, and don't make it a `<dialog>`: LastPass moves its prompt inside any open one, so
the prompt would shift and disappear with the popup.

A successful `/signed-in` callback returns to home and reopens Account, Login history or Team
if sign-in started there. Mailed invitations enter at `/invited` and continue at the sign-in host's
`/invitation`. The handoff requires the invitation, PKCE challenge and state, and holds
the fragment values in memory. An incomplete handoff asks the person to reopen the email. Recovery starts
at `/recover` and the mailed link opens `/recovery`. The address confirmation link opens
`/address`. Ordinary navigation, including **Back to app**, carries no tokens, code or pass.

### Signed-in Home and offline access

After sign-in, Home opens **Schedule**. Use the same navigation for **Cars**,
**Sheets**, **Recordings**, **Files** and **Team**. The member menu opens
**Your account** or signs out. **Manage membership** in Team opens the sign-in
site for protected actions. **Back to Team** returns to that section. In
**Files**, eligible members can open **Restore deleted files**. The app serves the same page at `/` and
`/race/desk` so existing bookmarks and installed apps still work.

Firebase Hosting applies its headers on successful responses, including proxied responses.
Both addresses of Home can register `/race/worker.js` and transfer files to
Cloud Storage. The worker's `Service-Worker-Allowed: /race/` bounds its scope.
Keep these exact rules last. Every other successful script response, including those on
the sign-in site, limits the scope to the empty `/no-service-worker/` path. The other
pages keep `worker-src 'none'`. Keep both protections in `cloud/firebase.json`, since a
Hosting error may omit CSP. Check existing browser registrations separately.

Both CI and Hosting build `cloud/race` with Node 22, `npm ci --ignore-scripts` and
`npm run build`, writing the Vite bundle under `cloud/web/race`. Run those commands once
before using the desk server with local pages. Run `npx playwright install chromium` and
`npm test` there for the desktop and phone journeys against a loopback API fixture.
Set `RACE_SCREENSHOTS` to a directory outside the checkout to capture both views.

Sign in online first. Install Inferno Racing from the browser and open the
installed app online once. For offline restarts, use the installed app or
`/race/desk`. Reloading `/` requires a network connection. The worker caches only the
public shell and its assets. The API returns a complete authorized snapshot. A matching
session mark is required to reopen it. The outbox and private setup drafts stay in
origin storage, bound to team, person and membership. On reconnect the app reads before
sending pending operations with their original identifiers. While entries remain, the top bar shows
Unsaved changes with a count. Open it to review pending entries, resolve conflicts
or discard rejected entries. When the last entry clears, the previous page returns. Expired sign-in leaves work pending. Re-enter as the same member.
Signing out clears the snapshot and private drafts. Unsent entries wait for the same membership.
Browser eviction or clearing site data also removes local-only work. Backups cover only
what reached the server. Revocation takes effect on the next successful access check.

### Race day conflict alerts (#438)

Open **Notifications** in the top bar for changes on this device that need
a decision. Successful saves and edits waiting for a connection stay out of
the list. Opening a notification or marking it read clears its unread marker.
It stays under **All** until the entry is resolved. **Unsaved changes** also
includes edits waiting to send. The app requests storage protection automatically
and warns when pending edits may be lost. Reconnect to share them with the team.

Use the gear in **Notifications** to turn device alerts on or off. The list
works even when the browser blocks notifications or storage protection.
On an iPhone, add Inferno Racing to the Home Screen and open it there before
asking for notification permission. Before a weekend, open the app online
and verify access with the account you intend to use. The session guard
reports whether the session is fresh but does not give the app its end time.

Push defaults to off. To enable it in a deployment, generate a distinct
P-256 Web Push VAPID pair per environment with a trusted Web Push tool.
Store the JSON object with fields `publicKey` and `privateKey` as a single
Secret Manager version outside OpenTofu. Use unpadded base64url for the
65-byte uncompressed public point and 32-byte private scalar. Grant just
the web server's runtime identity Secret Accessor on that secret. Set
`RACE_PUSH_SECRET` to its resource name (`projects/PROJECT/secrets/SECRET`)
through the release configuration. Keep both the private key and subscription
URLs out of logs and build inputs. The web app uses the deployment's web
origin as the VAPID contact. After rotation allow ten minutes for cached
keys, then disable and re-enable alerts to refresh a subscription.

The browser keeps its own subscription. The desk remembers the consenting
team membership on the device and attaches the endpoint only during a
sync. The server checks the session and the view mark and sends an empty
notification only after a conflict. The push service receives a signed
request, short lifetime and a fixed topic. It learns timing and endpoint,
without any team or setup content. Only Apple, Mozilla and Google push
service hosts are accepted. The server stores neither subscriptions nor
delivery jobs. Another member's change by itself does not trigger a push.
The originating desk must be open for sync. Repeated alerts may coalesce.
A provider refusal or timeout leaves review in Unsaved changes. Disable alerts
on a shared device before handing it over. Revoke the browser's permission
to block delivery of any outstanding alerts.

Verify on a physical iPhone before release. Install from Safari, opt in on
the Home Screen, edit offline, change the same row on another device,
then reopen online. Check for a generic notification that opens Unsaved changes,
verify both edits are available and resolve once. Repeat with notifications
denied, storage persistence refused and sign-in expired. Compare delivery
times, browser storage retention, Secret Manager reads, Cloud Run duration
and network charges. No paid push broker is required. Provider delivery,
billing and iOS storage retention still need real-device checks.


After a staging deploy, check the headers on the main and sign-in sites:

```sh
for path in / /signed-in /invited /race/desk /race/worker.js /app.js /version /no-such-page; do
  curl -sS -o /dev/null -D - "https://staging.inferno.racing$path" |
    grep -iE '^(HTTP/|content-security-policy|service-worker-allowed|cache-control)'
done
```

The pinned record holds the browser and Hosting measurements.

### Recording review · #1048

On **Schedule**, an engineer can add data to a stint. Choose **Manual entry**
to record actual pit times in the venue time zone without linking a logger.
**Upload logger data** opens **Files** in the same tab. Uploads continue
when you switch sections. After processing, return to the stint on **Schedule** and choose **Link an existing upload**. Select one or more files
from the same logger and check the car, times and coverage before confirming.
Another stint can use a different part of the same recording. Missing coverage
stays visible. A later file can extend a partial link.

The desk submits the chosen files, stint, actual times and the review digest
together. The server checks the digest and clock corrections, clips each
new fragment to the pit interval and records the decision in one transaction.
If another edit changes the evidence, review the updated data before trying again.
The original recording stays unchanged.

**Recordings** also lets engineers inspect unmatched files, enter an observed
pit interval, hold a disputed period and review competing plans. Each observation
has a stable team key and original millisecond offsets. A correction creates
a new fragment or clock revision. A different disputed observation gets its
own key. A manual decision needs a reason. The team anchor, row versions and
operation receipts also cover logger assignment, clock correction and channel
profiles.

The parser groups consecutive corrected laps between out and in laps.
Each source stores half-open recording ticks and proof bits for pit exit,
pit return, a full lap and the GPS trace (migration 0029). Older imports
stay available for manual observation. During normal online sync a planner
with an empty queue submits one outstanding period per refresh through
`review.detect`. The server rechecks membership, the review digest and all
evidence. GPS v1 keys use the team, opening recording and period ordinal.
Exact adjacent boundaries on the same serial can join across files.

Automatic acceptance requires a reliable GPS clock, continuous speed
coverage, both slow pit edges, a full lap, one containing planned stint,
a confirmed logger/car assignment and matching vehicle claims for every
piece. Competing plans or periods, incomplete evidence and clock edits
require review. Holds and manual placements take precedence.
A disputed or changed source stays out of a confirmed stint until reviewed.
Retaining earlier approved fragments depends on each fragment's identity, the
logger serial on the accepted stint and that recording's absolute clock revision.
A clock correction replaces the entire offset. Neither source UTC nor sample
ticks are rewritten. Files lacking a placed clock or logger serial can be
inspected and held for more evidence.

The worker forwards channel names and units with newly parsed recording metadata.
Files parsed by older decoders may have an empty catalogue. A car profile selects
a revision on the first confirmed placement, or an engineer can pin one directly.
Editing a recording changes only its own source preferences. Publishing a new
revision changes subsequent defaults. Reapply intentionally to revisit a pin.

The team-scoped review document exposes raw catalogue entries and the
`review.windows` selector for #437. Join on recording identity and keep
`firstMs <= tick_ms < limitMs` for the selected fragments only. The analysis
engine reads the original samples, with their validity and ordering, from the
existing recording dataset. Resolve each standard key independently using
`review.bindings`. Only a resolved binding permits `raw * factor + offset`.
The web review reads the catalogue and approved windows. Rendering sample traces
and inferring pit times from them belong to #437.

On **Schedule**, one signed-in telemetry read covers all linked stints in the
selected event. The server selects complete full laps inside approved windows,
ordered by their start. Each stint shows the timeline lap numbers and fastest
time. Missing crossings leave the list empty. The display never estimates a lap
from pit times. An incomplete or oversized reply (over 2,000 laps) is discarded.
The viewer clears times on a changed review, pending link edit, loss of online
access or expired membership. It cancels the old read when the selection changes.
An environment with the route disabled omits the panel. Responses stay in this
view's memory and never enter the offline snapshot or operation queue.

To reproduce the review journey on both desktop and phone after the app build,
run `npm test -- -g 'Review a proposed'` under `cloud/race`. Set
`RACE_SCREENSHOTS` to an existing folder outside the repo to save the desktop
review. The API receipt test runs against PostgreSQL with fixed observations.
The browser test supplies the review response and injects a stale placement.

## The ledger

Migration 0019 creates `operator.security_ledger` in PostgreSQL. The sign-in
role's changes to accounts, addresses, credentials, memberships, team state
and support access fire row triggers generated from `SecurityPolicy.Writes`.
The grant test requires one classification for each application insert,
delete and writable update column. The trigger records IDs and categories
under a transaction-local UUID. Rollback removes the events with the write.

During the staging rehearsal for #435 the database is the only source of
these events. Sign-in can insert and read them. It cannot mark them protected
or delete them. There is no pruning or independent writer yet. Loss of the
primary and its recent history can therefore lose revocations. A restore
from before 0019 has no ledger baseline. Keep this phase staging-only.

The unused Tokyo bucket `<project>-ledger` is behind a switch with IAM-only
access and no writer.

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

After cancelling an inactive session, the hourly job lists its exact incoming name, first
among live objects and then, if absent, among soft-deleted objects. An empty result releases
the reservation. A failed or ambiguous lookup leaves it charged for another attempt.
For completed uploads that failed verification or expired, cleanup clears the session URL
and keeps the closed row until the retention deadline. For a live object this is 16 days
after upload completion, with at least 14 days left if lifecycle deletion is late. For a
soft-deleted object the job uses Cloud Storage's `hardDeleteTime`. Both quota checks stop
counting the row at that deadline, even before the hourly job removes it. A successful
upload counts as a stored original. A device receipt adds no second charge.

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

The bucket CORS configuration lists only the environment's web app, method `PUT`,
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
Production has the same resources behind its identity switch. After the release that first makes
them, read back the bucket permissions, including inherited grants and the legacy Cloud Build
account (#602), verify that the server cannot list, overwrite or delete objects, and take one
real file from upload to BigQuery, then purge it. Still open in both environments: access
logging (#941) and
whole-team purge of storage objects (#734).

## Imports

`infra/modules/platform/imports.tf` runs the import of each stored file (#437 E1), with
the raw store:

    the server, when a file is stored --\
    the hourly job, for one overdue  --> the queue "imports" --> the worker --> the parser

- **The queue** (Cloud Tasks) hands the worker ten files at once at most, and tries each three times. Its
  own configuration says where a task goes and as whom, so the server and the hourly job, which may only
  add to it, can start an import and nothing else. Adding also takes the right to act as the queue's
  account, `importer`, which can do nothing but call the worker. A file may be queued twice: the worker takes it once.
  When adding fails, the upload is stored all the same and the hourly job adds it. That job also
  marks an import that stopped part way as failed. A file the parser refused is not tried again.
- **The worker** is the services' image and signs in to the database as `worker_role`. It gives the parser a
  link that reads one original for ten minutes, which it signs as its own account, and stores what comes back
  as Parquet in `<project>-samples`, which BigQuery reads in place (`cloud/Worker/Warehouse.cs`). It
  can read an original by name but not list them, and add to the samples or remove from them but not replace
  any. In BigQuery it owns the datasets it makes, one a team.
- **The parser** is Python, with an image of its own
  (`src/motorsports_data_notebook/cloud_etl/Dockerfile`), built again when its inputs change. It
  takes one file at a time and its account has no role: the link is all it is given.

**Recording structure** (#437). For AiM, the parser also stores the GPS layout, corrected
half-open lap intervals in recording milliseconds, proposed channel names from the built-in
profiles and the telemetry registry, and sensor decisions inside and outside laps. The worker
checks this third file against the recording's fingerprint and structure revision. It
publishes the complete result with one create-only write under `parsed/structure-v2`.
The team's `structure` view joins it to the original facts by recording ID and fingerprint.
A logger without a motion decision stays available to raw queries.
A sensor decision applies to the clock on which it was made. Split recordings need a
shared calculation over the approved offsets before they can supply a session verdict.

Neither service answers a caller Cloud Run does not know. The pipeline's checks ask with an identity token
for the service's own address, and require a request with none to be refused.

The samples' bucket keeps nothing deleted, since the originals can be parsed again, and drops names that
end in `.unchecked` after a day: files stored only for BigQuery to check them.

**A refused file** (#1118) keeps its row, with why. A day later its original is no longer counted and the
hourly cleanup removes it when it comes by. The same bytes are then refused at once, to a browser with the
reason, until someone purges the row. An import that failed can be tried again from **Files**, one file at a time.

**Deleting a file** (#1117). The server queues a deleted, restored or purged file like a new one. When none of
a recording's files can be seen, the worker removes its Parquet and BigQuery no longer shows it, a few
seconds later. A restored file is imported again from its original, and the recording keeps its id. When the
last file is purged, by a person or after 14 days, the recording's row goes too. The worker holds the team's
upload lock while it removes, so a file restored meanwhile is imported after it. It also leaves a Parquet file of no
rows, `recording_id=none`, because BigQuery fails a query over a folder with no file (#1143).

**Leftovers.** Each hour the job queues every team that still has a recording to remove, and a twenty-fourth of
the others. For each the worker compares the team's recordings with what is stored. It removes Parquet that no
recording keeps, and has a recording that is not whole imported again. It logs how many of each.

**Upgrade and repair** (#437 E6). The check marks up to 100 incomplete recordings per
team per pass. That includes each old recording missing its revision 2 structure. The next
hourly pass adds the team's files to the existing import queue, up to 200 files across teams.
Workers replay the original through the parser. The ledger reports parsing, parsed, loaded
or failed. Create-only writes preserve both native files, and a changed fingerprint fails
before publication. An interrupted attempt can be delivered again. The next complete import
or daily check also installs the structure view, replacing its earlier definition if present.
Deleting a recording removes all three files. A restore uses the same queue and recording ID.

**Replay progress** (#437 E6). One team's check admits up to 100 missing
recordings together. Each becomes a child on the existing recording row,
with its request time and the same batch ID. Marking the recording absent
closes reads immediately. A repeated request keeps the first parent and a
second missing result reopens its own child while any sibling is unfinished.
An original or another verified source can restore a child. Completion
requires every retained child to have committed its load. A file tombstone
blocks its attempts and the last source's purge removes the child from the
denominator. Purging the team removes the progress too. A completed child
can join a later batch after its parent closes. The hourly job records at
most 100 oldest unfinished or recently completed parents. The one-hour
completion window is an operator report, independent of audit retention.

New uploads go straight to the existing queue. The hourly repair scan
alternates uploads and replay, one turn per team in each lane. A dispatch
lost before delivery becomes eligible again in 15 minutes. Team locks
serialize scheduling with deletion. A new claim replaces the previous
ticket and the parser and load callbacks check that ticket again.
The hourly scan retries stopped replay attempts up to three starts in
all. The queue can redeliver a task. An incomplete batch stays open when
automatic retries end. Inspect the import alert and reconcile the verified
original through the normal import path before continuing.

`stored_at` is upload completion, `parsed_at` is the last committed parser
result, and `loaded_at` is the last successful worker load. Old history
can be unknown. The job reports elapsed replay time and observed delays
between these stages. `available_at` stays unknown until the authorized lap
reader supplies a serving observation. A warehouse load alone cannot establish it.

## Stored files

Every kind of file kept for a team, by the folder in its name. A new kind needs a row here (a test checks)
and, in the same work, its deletion, its purge, what finds its leftovers, and its part in the purge of a
whole team (#734) and of a test team (#980).

| Folder | When its file is deleted | When it is purged | What finds leftovers |
| --- | --- | --- | --- |
| `incoming` | Not shown to anyone | The bucket drops it after two days | The bucket's own rule |
| `raw` | Kept for 14 days, to be restored | The hourly job removes it, and Cloud Storage forgets it 14 days later | The hourly job lists the bucket, a page an hour |
| `parsed` | The worker removes it with the last file seen | Gone already, and the recording's row goes | The worker compares each team once a day |
| `selections` | A signed link expires after five minutes | The private selections bucket drops every shard after a day with soft delete disabled | The bucket’s own rule covers failed exports and deleted teams |
| `unchecked` | Not shown to anyone | The bucket drops it after a day | The bucket's own rule |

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

Open `https://auth.staging.inferno.racing/operator` for staging or
`https://auth.inferno.racing/operator` for production, and sign in to Google through IAP. The
sign-in service redirects it to the environment's `MasterOrigin` (`cloud/Service/Deployment.cs`),
the only address whose page the API accepts. The console opened on another `run.app` address
of the service forwards there too. `/operator` gives no access by itself. The application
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
| `cloud/staging/` | The logo and favicons with their hues turned 140° (red to green), which staging's `hosting` step copies over the sites' own; a changed logo or favicon needs its recolored copy here |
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
   3. Staging's `image` builds the commit's one image, and the parser's when it has changed. Production's `resolve` takes the two
      previously marked by staging. There is no production rebuild.
   4. `guard` and `migrate` run if the database exists.
   5. `deploy` creates candidate revisions without traffic. `check` verifies each commit,
      service identity and database health, through IAP or with an identity token when applicable. `traffic` moves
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

### 6. The owner's mail when the job runner stops

`infra/modules/platform/runner_alert.tf` monitors completed executions.

| Alert | Opens | Closes |
|---|---|---|
| The job runner failed | First failed execution | Two to three hours after the last failure |
| The job runner has not run | No finished execution for 3½ hours | Next finished execution |

The alerts mail once on opening. The absence alert needs a point after creation or
modification of the alert and does not see a deleted job. `check` verifies the
last finish separately. The job also fails, and so mails, when it cannot queue imports, when an import was
given up on in the last hour, and when a file has waited for over two hours (#1119). Its log names each file
and team by id. A file the parser refused is not among them. The owner's email channel is created outside OpenTofu state,
and alert definitions ignore channel membership.

```bash
infra/bootstrap/owner_alerts.sh make   staging
infra/bootstrap/owner_alerts.sh check  staging
infra/bootstrap/owner_alerts.sh remove staging
```

`make` prompts for the address and does not echo it, creates or updates the channel
labelled `mails=owner`, and preserves other channels. `check` checks alert, channel and
job health without reading the configured address. After applying a change to
`runner_alert.tf`, run `make` and `check` again. The production switch must be on for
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
just cloud-test          # The services' tests
just cloud-snapshot      # Regenerate schema and statements under cloud/Snapshot/
just cloud-infra-check   # OpenTofu plans, shell checks and deploy tests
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
verification just as in the browser. The same [retention rules](#raw-upload-storage)
apply to failed or expired transfers. A 401 pauses the helper.
The hourly job asks the guard for up to 100 inactive device and browser sessions
in total, least recently tried first, issues a bounded DELETE to each validated storage URL
and acknowledges successful cancellations. An inactive reservation with no attached URL is
released without a provider call.
The session URL itself authorizes cancellation. A provider
failure leaves that entry for another attempt. Revocation prevents commits immediately,
although a storage URL can still accept incoming bytes until cancellation or provider expiry.

## The test tool

`cloud/TestTool` acts as test users on staging: `just cloud-test-tool new-team NAME [--member]`,
`sign-in ADDRESS` or `acceptance`. It starts the `make-team` job with `--test`, as gcloud's account
or the build's, then uses the product's own routes with a software passkey. With `--member` the team also gets an
engineer, enrolled after its owner. Each user is kept in
their own file under `~/.local/share/inferno/`. With `--local` first, each does the same against
`just cloud-run-signin` and `just cloud-run`, both running, without gcloud; files go in `local/` there.
For browser uploads at a desk and `--local acceptance`, also run `uploader/Testbench/start.sh`.
The Debug web server creates its bucket and forwards the page's resumable PUTs to Testbench on
loopback through `/local-storage`, with the validated session URL in a header outside URL logs.
This run proves nothing of Google Cloud, such as IAM or storage's CORS answers.

The acceptance run makes two teams, uploads random bytes from the page in a headless Chrome and a real log
with the uploader's transport. On staging it waits until the log is imported and the bytes are refused
([imports](#imports)). It checks that the second team reaches neither file. After a failure
too, it purges the files and revokes the uploader. The empty teams stay with their owners until a
route marks a team for deletion (#980, #731). It does not prove real mail, a real authenticator,
the sign-up page in a browser, or the Windows uploader above its transport. With
`INFERNO_TEST_CHROME=PATH`, `just cloud-test` uses that Chrome in place of a stand-in.

## Desktop upload integration test

The optional [uploader test](../uploader/README.md#storage-testbench) uses a local PostgreSQL cluster
and Google Storage Testbench. Only the test build with `UploaderTestbench=true` references
the desktop client. Service binaries and ordinary test runs have no dependency on the emulator.

## Staging recovery rehearsal

Run `bash cloud/Drill/submit.sh` at the repository root after staging deploys
master. The script checks the remote SHA and submits a separate Cloud Build
from the tracked source. Ordinary deploys never create recovery instances.
Run `bash cloud/Drill/test.sh` locally to exercise failure cleanup with a stub.

The test tool creates two synthetic teams on staging, enrolls a spare passkey
and uploader, records a time and revokes both. It checks live refusal and
fresh sign-in for each owner. The job waits for PITR, restores to that time,
then clones the current primary for a disconnected source. Both copies hold
staging data. The short-lived Cloud Run job uses the existing migrator identity
and mounts only those two sockets. It checks the test rows and deletion event,
runs [replay](../cloud/Recovery/README.md) twice, and checks the two owners,
revocations and zero new events on the second pass. The copies serve no HTTP
traffic. Local tests exercise sign-in and team isolation on a replayed copy.

The build deletes its job and both instances on normal exit or script error.
A hard stop or failed provider operation can interrupt cleanup. Verify that
`drill-<run>`, `drill-target-<run>` and `drill-source-<run>` are absent
after every run. The suffix is the first 20 hex digits of the build ID.
For a leftover clone from a failed, timed-out or cancelled build, verify
its clone operation in Cloud SQL. Run
`PROJECT_ID=inferno-racing-staging BUILD_ID=<failed-build-id> bash cloud/Drill/rehearse.sh cleanup <clone-operation-id>`.
The script checks the failed build and operation target and waits for
creation to finish before removing that copy. The copies incur temporary
Cloud SQL charges. The synthetic teams stay on
staging under the same lifecycle as other test teams. No vault is involved.

## Independent recovery vaults

The Osaka vault definitions for #435 share the backup and monitoring module in
`infra/modules/vault`. The staging root is `infra/envs/staging-vault` and the
production root is `infra/envs/vault`. Run `just cloud-infra-check` to check
their plans with mocked providers, exercise the workflow fixtures and run the
existing deployment checks. These roots are inactive. The staging pipeline
continues to apply only the existing platform root until #917 activates the
staging vault after its project, state, role and channel setup. Production
vault setup is the dormant account's responsibility.

### Setup versions and observations

Migration 0023 adds the engineering records behind the race API. The server copies the
application starter into a team template on first explicit save. Revisions keep their own
ordered fields, canonical units, optional ranges and choice codes with matching English
labels. The server role can insert and read definitions, versions and readings. Only a
note's text, deletion mark and edit metadata can change through the note update statement.
Every subject, cell and history edge includes the team in its foreign key.
The web role may mark a car for deletion. It cannot delete the row or rewrite its ID.
The purge job must clear a stint's setup assignment before removing its car.

A setup version belongs to one car and pins one template revision. A fork starts from an
authorized parent on that revision, applies explicit clears and replacements, and stores
the complete result. Its optional reason is a note. A stint stores one assignment. The
car/version foreign key is checked at commit so the car and assignment can change in the
same transaction. Saving and assigning uses the expected stint version and the same
operation receipt as the rest of the day's plan. A scoped reader sees versions through
visible stints, including their fields and notes. A parent outside that view is omitted.

The measurement group records the observation time and one session or stint. Each populated
position has one original reading. A correction links to the prior reading in that same
group, field and position. A unique predecessor and a partial unique index on roots prevent
competing corrections and duplicate originals. The client can resolve environmental values
per field from those observations without writing inferred values into the setup or group.

### Setup and condition queries (#437)

Telemetry uses the approved stint’s current race snapshot. A change to any returned
cell changes the selection revision. Join on `session_id, stint_uuid`. Multiple files
in the same stint produce one set of rows.

- `setups` gives `setup_version_id, field_key, field_position, target, units`. Only
  the version assigned to that stint contributes cells. Targets are decimal strings
  in the canonical unit, choice codes or booleans. Free text stays private.
- `measurements` gives the surviving value of each observed cell in each independent
  group, plus the environmental observations used from its session. Read `reading`
  in `units` (canonical or custom). `group_id, reading_id, source, measured_at, phase`
  identify the observation, correction, stint or session origin, UTC instant and
  optional run phase. An absent corner contributes no row.
- `conditions` chooses one environmental reading per field, position and unit.
  A direct stint reading wins. Otherwise the closest same-session reading to actual
  pit-out wins, including later observations. Equal distances prefer earlier UTC,
  then group ID. The reading is text to accommodate the separate `track_condition`
  code, whose stint value overrides the session and has no group or observation time.

### Race data deletion and recovery (#438, #443 K8)

Owners and admins use Delete, Restore within 336 hours or Purge on a marked
item to waive the remaining time. The hourly job rechecks up to 100 marks in
oldest-first order under the same team lock as planning. It records the IDs of
removed subjects before cascading, advances the team version and commits the
receipt and removal together. Repeating the job is safe. A fresh operation ID
cannot create a deleted subject again. An event owns its sessions, which own
their stints, notes and measurement groups. Deleting a car removes its setup
lineage and assignment while preserving stint times. Retirement keeps all links.

Leaving preserves the person's history. Remove active membership on the
sign-in site before individually deleting a person. Hand over ownership first
for an owner. The purge clears driver assignments. Where the original upload
still requires attribution, retain an anonymous anchor and replace its displayed
file names. Originals can contain names. Delete those files separately.

Before restoring service after backup recovery, isolate both teams and keep
clients offline. Reconcile the independent access and deletion ledger after
the backup cutoff. Reapply ended memberships, ended sessions and purged IDs
before admitting traffic. Remove restored scope rules until verified against
independent evidence. Keep narrow memberships scoped so empty rules deny all.
Use fresh sessions and compare both teams' cars, setups, versions, stints,
recordings, notes and measurements. Check that hidden relationships stay hidden,
a restored parent retains its children's IDs, a repeated purge does nothing,
and a queued stale write cannot replace a newer edit or recreate an erased row.
Retain the measured duration, recovery point, missing records and costs with
the recovery log. PostgreSQL receipts alone cannot recover later deletions
from an earlier backup. Keep access closed if independent evidence is missing.

### Scoped telemetry proof (#437)

On staging, POST `/api/telemetry` with the same signed-in cookie, origin, session
mark and write header as `/api/race/read`. Both properties are required, for
example `{"relation":"laps","sessions":null}`. A session key joins the event
session and car UUIDs with an underscore. Use `null` for all visible sessions
on metadata reads or pass a list of permitted keys to narrow the selection.
An empty selection gives no access. Unknown keys fail the request.

The API accepts a fixed report name. The schedule requests `schedule` for
complete full laps. The Python reader requests metadata and reports by name
and executes the engineer's SELECT in DuckDB. SQL text, bucket names, object
names and export destinations are never accepted as request parameters.

#### Granting file access

The reader requests `files` with one to 64 session keys. The service uses
live PostgreSQL approvals to choose the files. It rechecks that scope after
signing and before sending any links.

- A single unscoped window that covers a whole recording can use its
  published sample Parquet directly. A fixed BigQuery check verifies that
  every physical tick fits the window, including any negative ticks.
- For other windows, BigQuery writes only authorized samples to a fresh
  `t/{team}/selections/{selection}/` prefix. Filtering precedes ordinal
  numbering so gaps cannot reveal the number of excluded readings.
  The service checks the completed shard list before signing it.
- Each manifest row contains `recording_id` and `url`. A null recording ID
  identifies a shard with session, recording and stint keys in the file.
  Clients send no application cookie or Google credential to storage.
  A reader must discard an incomplete response, an expired grant or a
  changed revision and request fresh authorization.

The server still needs direct access to the external tables for fixed
reports. End users receive no bucket role, listing permission, service
account token or ability to sign arbitrary requests. Signed links are
transferable bearer credentials. Keep them out of caches, logs and pins.

For example, run this query through `Telemetry.sql()` on the selected sessions.

```sql
WITH peaks AS (
  SELECT session_id, lap_num, MAX(value) AS peak
  FROM samples
  WHERE channel = 'speed_ms'
  GROUP BY session_id, lap_num
)
SELECT session_id, lap_num, peak FROM peaks
JOIN laps USING (session_id, lap_num)
WHERE lap_type = 'full'
ORDER BY peak DESC LIMIT 50
```


#### Relations and clocks

- `recordings` identifies each approved window by session, recording and
  stint with `low` and exclusive `high` in logger milliseconds, corrected
  `offset_ms` and recording origin `zero_utc`. `catalog` shows raw channels with samples inside the window,
  logged units, storage type, interpolation, conversion factor, bias,
  resolved unit and standard key
  where available. `verdicts` holds the in-lap and outside-window motion choices.
- `samples_raw` keys a reading by session, recording, raw channel and `ord`
  (zero-based logger order within those visible samples). `tick_ms` is the
  recording clock, `t_session_ms` adds the clock-corrected offset, and `utc`
  is the corrected instant. Floating and integral measurements keep separate
  `f` and `i` columns. Both null means no reading. The invalid flag also
  covers nonfinite floats. `samples` uses the resolved channel and unit,
  keeps the raw name and returns null for invalid readings. Tied ticks keep
  their relative order. Motion corrections and resampling happen in M0.
- `stints` uses session and stint UUID. `pit_events` uses reviewed pit-out
  and pit-in on both the UTC and session clocks. Those instants can differ
  from the first and last authorized sample ticks.
- `laps` keys complete half-open lap intervals by session and lap number.
  Their clocks are session milliseconds. `crossings` gives the start of
  each full or in lap. A sample outside a complete interval has null lap
  number. `lap_figures` recomputes duration in milliseconds and minimum,
  maximum, arithmetic sample mean and valid count of speed in m/s. Missing
  speed leaves count zero and the three values null. The same lap query computes
  speed in km/h, brake, throttle, logged distance and observed and moving
  seconds. `motion_status` gates signed peak braking, absolute lateral
  peak and total and corner heat in g²·s. A discard anywhere on the
  speed clock suppresses the lap's motion figures. IMU, swapped and
  rotated IMU and logged GPS acceleration use authorized lap support for
  interpolation. Position-derived fallback, split recordings and scopes
  lacking the original verdict return null motion figures. Recomputing
  with a narrower interpolation range can change edge values.
- `corner_figures` yields fl, fr, rl and rr for each lap, including
  empty corners. Pressure (bar) and internal temperature (°C) include
  first and last valid observations, minimum, maximum, mean and first
  valid time in lap seconds. Pressure rise is the least-squares slope
  in bar/min over at least one second. Surface temperature statistics
  use the per-tick mean of up to eight zones on the longest zone clock.
  Both figure queries require an explicit selection of at most 64 sessions.

The server builds half-open recording windows from current PostgreSQL membership,
scopes, accepted fragments, live files, logger assignments and clock revisions.
Those windows constrain samples and complete lap intervals before numbering or
selection. Clock corrections align fragments to the first approved file. Overlap
refuses the read. A profile pin replaces the parser's suggestion for each covered
standard, including unresolved choices. Its resolved bindings include overrides
and conversion to the pinned unit. Whole-file fingerprints and motion decisions
are withheld on partial windows or scoped membership. Pinned mappings also
require fresh motion decisions in the reader.

The service account can submit jobs, read the structure view and its
`recording_file` and `structure_v2_file` inputs, and read `sample_file`. External Parquet wildcards
require object listing and reading across the samples bucket. These permissions
span teams in staging. Only the service selects the dataset, using the team
authenticated by PostgreSQL. The new grants and endpoint are disabled in
production. The service limits each query to 1 GiB billed for metadata or 32 GiB
for plans reading the sample files. It allows 50 seconds of
job time, 55 seconds overall and 768 MiB of uncompressed output. It checks the
session and the live windows again for each returned page.

In staging the server has `bigquery.tables.export` only on team `sample_file` tables.
It can create, delete and list selection shards in the private
`<project>-selections` export bucket for partial recordings. The server can call
`signBlob` on `parquet-reader`. That account has only `storage.objects.get`
for published sample objects and exported Parquet shards. Each V4 link allows
a GET of one object for five minutes. Anyone holding the link can read it until
expiry or object removal, including after a membership or scope change. Keep
the links out of logs.

The compressed NDJSON response starts with column names, ordered types and
a revision of the visible windows. BigQuery reports include processed bytes.
A final `{"complete":true}` marks success. Sample bytes travel directly from
Cloud Storage to the reader. The HTTP response limit above applies to
metadata and manifests. Check file sizes separately.

During staging acceptance, use two teams and a scoped member. Verify that
changing an object path fails in storage, a shared recording yields only
the approved ticks and a revoked membership cannot request new grants.
Check that the previous link stops working at expiry and that an abandoned
export is eligible for lifecycle deletion. Never paste a signed URL into
a test report.

### Entered facts beside the recordings (#438 F9)

PostgreSQL is authoritative. A successful race write advances the team's
`data_version` and records the version and digest of each changed fact in
`team.entered_stamp`. A delete replaces the digest with null. There is no event queue
or copy of a note in that table. The projection in `cloud/Data/EnteredSchema.cs`
lists the engineering columns explicitly. The commit entry resolves the team from
the active database session. The separate job entry can inspect that projection
but cannot supply values. Access rules, account details, names of people,
explanations, feedback, open drafts and private text cells have no export path.

**Environments.** The staging raw store enables `INFERNO_ENTERED_PROJECT` on
the server and hourly job. A deployment without that setting streams nothing.
For entered facts the server can look up dataset and log metadata and stream to team logs only.
The job can make a dataset, maintain views, read the inputs to the approved
window view and compare and repair the entered log.
The import worker can still install the external views if the job made the
dataset first. These bindings live in `infra/modules/platform/entered.tf`.
Data stays in the recording dataset `team_<32 hex digits>` in Tokyo.

**Save and repair.** After PostgreSQL commits and before returning the result,
the server sends the changed rows with BigQuery streaming inserts. An empty
batch, replay, conflict or denied operation sends nothing. Allow two seconds
for that attempt. Failure, including a partial row rejection with HTTP 200,
leaves the accepted save in place. The hourly run provisions empty destinations,
checks the PostgreSQL and BigQuery versions by table and row key and streams
missing or outdated rows again. Every run covers the daily comparison. Read
`entered:` in the jobs log for totals. A failure or an unexpected key warrants
review. One team failing does not stop checks of the other teams.

**Querying.** Use the typed views rather than the private append log. Each
view chooses the largest data version before hiding tombstones, so neither
delivery order nor duplicate suppression determines the winner. For example,
in the team's own default dataset run

```sql
SELECT r.id AS stint, c.name AS car, v.key, v.field_position,
       v.number_value, v.canonical_unit, v.text_value
FROM stint r
JOIN car c ON c.id = r.car_id
JOIN setup_value v ON v.setup_version_id = r.setup_version_id
WHERE v.key = 'target_hot_pressure'
```

The ids of people are join keys only. The `approved_stint_window` view uses
the approved recording's original UTC origin and serial with the current clock
correction. It checks the latest assignment, car and logger and the accepted
fragment's clock revision. A changed fragment needs a fresh approval. A later
file cannot displace a different, already approved fragment. A window carries
the pinned setup and channel profile revision when present. Both bounds use
ceiling to the next whole millisecond, so a sample on a shared boundary belongs
only to the next stint.

```sql
SELECT w.stint_id, s.recording_id, s.tick_ms, s.channel, s.f, s.i,
       TIMESTAMP_ADD(w.corrected_origin, INTERVAL s.tick_ms MILLISECOND) AS utc
FROM approved_stint_window w
JOIN sample s ON s.recording_id = w.recording_id
             AND s.tick_ms >= w.first_ms AND s.tick_ms < w.limit_ms
```

The window exists independently of the sample view. The hourly job upgrades
existing team views on its next run. Parquet and its original clock stay intact.
Measurements retain original and corrected values in separate rows, joined
with `supersedes_id`.

Marking a subject hides it and the rows owned through it. The log retains an
ID-free key and version fence on deletion to block late, retried saves. The
hourly job also removes the superseded payloads, retrying when BigQuery refuses
to change a row still in the streaming buffer. A restore is a newer save.
For a rebuild the job can start with a missing log. It provisions the table and
recreates every current row through the same streaming path, including fences.
On staging, record the commit time and the first time a query sees the new
`data_version` for a new car, its rename and a changed setup. Verify the fifty
queued saves by exact keys and compare again after the next sweep. Only the
release pipeline applies the configuration.
