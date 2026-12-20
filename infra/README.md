# Cloud infrastructure and releases

The cloud system in Google Cloud, in two environments, released from this repository (the first
deploy is issue #449; identity, #434, is being built on it). Staging follows master; production
follows releases.

| | Staging | Production |
|---|---|---|
| Project | `inferno-racing-staging` | `inferno-racing-prod` |
| Released by | a merge to master whose workflows all pass | publishing a release |
| Site | `staging.inferno.racing` | `inferno.racing`, `www.inferno.racing` |
| Hosting's own address | `inferno-racing-staging.web.app` | `inferno-racing-prod.web.app` |
| Sign-in host (#434) | `auth.staging.inferno.racing` | held back: `auth.inferno.racing`, by the switch |
| Its site's own address | `inferno-racing-staging-auth.web.app` | `inferno-racing-prod-auth.web.app` |

Everything runs in Tokyo (`asia-northeast1`).

## Services, sites and production's switch

**One image holds every service** (#434 B10). Each service is a program in a folder of its own
(`cloud/Server/`, `cloud/SignIn/`), and a container of the image is the service its command names
(`command_of` in `cloud/deploy/steps/lib.sh`). The image is still built once per commit, marked
once and taken by production as staging ran it. Services are told apart by their Cloud Run
service, their service account and, later, their database login.

| Service | Is | Hosting site in front of it | Pages |
|---|---|---|---|
| `server` | the web server | the project's default site | `cloud/web/` |
| `signin` | the sign-in service (so far the pipeline's two routes) | `<project>-auth` | `cloud/signin_web/` |
| `master` | the master tool, behind IAP ("The master tool") | none: its own `run.app` address | `cloud/Master/pages/`, served by the program |

**Production is held back from #434 by one switch** (#433, ruling 57): `identity` in
`infra/envs/production/main.tf`, off. Staging has it on. Off, nothing #434 adds is in the
environment's plan (absent, not declared and disabled), and its run takes no step for it. One
thing is excepted (#433, ruling 85): production keeps the mail key's slot ahead of its switch
(`mail_key` in the same file: Secret Manager's API and the secret's empty container, with no
grant, nothing told to a program and no proof job; "Mail" below).

- OpenTofu's outputs `services` and `sites` list what the environment has; the `infra` step writes
  them for the steps that follow, and that is all a step knows of the switch. A step never
  decides by the environment's name.
- `infra/envs/*/tests/switch.tftest.hcl` hold each side without Google Cloud (`tofu test`, with
  the providers replaced by stand-ins): production's plan has no sign-in service or site, and of
  mail the slot alone; staging's has all of it.
- **The switch does not hold the image.** Production runs staging's image at every release, so
  every service in it has to start and answer with nothing #434 adds: no database, no second
  site. What the switch holds is infrastructure and steps.

**What a service knows of its site** (#434, slice 4; measured on staging on 2026-12-10 with a
temporary log line, since removed):

| Asked | Found |
|---|---|
| The request's `Host` behind Hosting | the service's own `run.app` address, for a custom domain and for `web.app` alike: it says nothing of the site |
| The site's name | arrives in `X-Forwarded-Host`, and Hosting replaces one the caller sent. But the service's `run.app` address answers the public directly, and there the caller writes the header: it proves nothing |
| Cookies behind Hosting | only `__session` arrives. On 2026-12-10, on a `GET` of `/version`, exactly one of it arrived: the first in the header, whether two or three were sent, on one `Cookie` line or two. On 2026-12-11, on a `POST` of an API route, **every `__session` sent arrived** (two and three; from Chromium 151, and from curl on one `Cookie` line and on two, over HTTP/2 and HTTP/1.1). Why the two differ was not measured, so nothing rests on either: the web server refuses a request with more than one, and one that does not answer to the page's mark |
| Cookies on the direct address | every cookie arrives; ASP.NET Core keeps the last of two of one name |
| Other headers | `Origin` and a header of the caller's own pass through unchanged |

So a revision is told its environment by the deploy step (`INFERNO_ENVIRONMENT`, in the module's
`settings` output behind the switch) and takes the web app's origin, the sign-in host's origin
and the relying-party ID from a table compiled into the image by that name
(`cloud/Service/Deployment.cs`): never from a request, and never compiled in under another key,
since production runs staging's image. Told nothing, as production is until its switch, a
service is as it was before #434; told a name the table does not hold, it stops at start.
A browser sends the cookie with the longer path first and then the older one, and any host under
`inferno.racing` may write a cookie for all of them, so another site there can put a `__session`
of its own in someone's browser, ahead of ours; a server that took the cookie's word would have
that person work in the planter's team unawares. Hosting has no setting for it, and
a `__Host-` cookie does not pass Hosting. So (#433, ruling 83): before sign-in the web app has
no cookie, and its page keeps the PKCE verifier and the state in the storage of its own origin;
after sign-in the page sends, with every request, a mark made from the token, and the server
refuses a request whose cookie does not answer to it.

Turning production's switch on is the owner's word, when the whole of #434 works in staging
(#434, slice 9): `identity = true` and `sign_in_domains`, merged and released. Whether the ledger's
retention is locked in production is decided then too ("The ledger").

## The database

One Cloud SQL for PostgreSQL 18 instance in an environment that has #434 (`modules/platform/database.tf`,
behind the switch; #434 B10): the instance `main`, and in it the one database, `inferno`.

- **Staging's is the smallest size, and stays so** (#433, rulings 60 and 78): shared-core, 25
  connections of which 19 are ours (measured, below), outside Cloud SQL's SLA, about ¥2,000 a
  month with its 10 GB disk. The next size is not bought for staging, and the connections are
  overcommitted until use shows a shortage (ruling 82). It runs all the
  time; stopping it while idle is #482. Production's size is ruled when production is switched on.
- **No password exists.** The built-in `postgres` user is given none and cannot sign in; a login is
  a service account signing in with its own token.
- **Nothing connects to the instance's address directly.** It has a public address with no
  network authorized, and a connection must come through Google's proxy
  (`connector_enforcement`), which is what Cloud Run's own Cloud SQL socket is (owner, 2026-12-09,
  in place of a private address on a network of our own, which the plan's "TLS set explicitly"
  would have needed). The encryption is the proxy's; who may use the proxy is an access rule of
  the project.
- **Statement parameters are never logged**, by two flags of the instance, so that no token's
  hash reaches a log (#443 K10.1).
- Backups nightly with point-in-time recovery, seven of each kept. It cannot be deleted by a plan
  or through the API until both protections are taken off, knowingly.

**Logins.** Each is a service account that OpenTofu makes a database user of, named as the
account without `.gserviceaccount.com`. An account holds two roles in the project, to reach the
instance through the proxy and to sign in as itself; what it may do inside the database is the
roles script's (`cloud/Schema/Roles.cs`), not an access rule.

| Login | Used by | In the database |
|---|---|---|
| `dbsetup@…` | the `guard` step | Cloud SQL's admin role, `cloudsqlsuperuser`: it makes roles and is not a superuser. Nothing else uses it. One connection |
| `migrator@…` | the `migrate` step | takes the role `migrator`, which owns the tables, and `guard_owner`, which owns the guard's functions; cannot make a role or a membership. One connection |
| `server@…` | the web server | takes `team_role`: the team tables through the guard, and nothing in `account` or `operator`. Eight connections |
| `signin@…` | the sign-in service, and the operator's commands, `operator-action` among them | takes `signin_role`: the accounts, and what a way in rests on; of the operator's actions, how each ended ("The operator's actions" below). Eight connections |
| `jobrunner@…` | the job runner (below) | takes `system_role`: deletes what has expired or been used in `account`, past its age, and reads of it only the columns that say so; clears the address of an invitation closed over 25 hours ago, the only invitations it sees, and deletes the audit entries written over 180 days ago, the only entries it sees, going through every team's id; deletes the support reader's entries past their 180 days and the operator's records past their ages by the guard's functions, and sees none of them; purges a team whose 14 days are over. Creates objects, and nothing more, in the ledger's bucket and the operator's log's (the endings of the break-glasses its purge ends), so a runner taken over could add false entries to either, though it could neither replace nor delete one ("The operator's log" below). One connection. The one login with settings stored on it (#650): a statement is cancelled after 30 seconds and a transaction left idle ends after 10 (`statement_timeout`, `idle_in_transaction_session_timeout`), so that a runner that hangs lets go of the rows it locked; the roles script holds every login to exactly its listed settings, and these are its sessions' defaults, which a session may change for itself |
| `master@…` | the master tool and its command `master-enrol` (below) | takes `master_role`: the operator's own accounts, keys, enrolments, sessions and ceremonies in `operator`, the actions it asks for and their approval, and reads the registry and the support list. Its account may start the job `operator-action` and no other. Two connections (one instance, a pool of one, and a command) |

| the support reader's | a person, by hand (below) | takes `support_role`: reads one team's rows after an entry, writes nothing. One connection. Not made by OpenTofu: it is a database user of the owner's own Google account, made by `bootstrap/support_reader.sh`, and its address is in no file |

Each login has a limit (`cloud/Data/ConnectionBudget.cs`), so that one cannot take every
connection. The limits are ceilings and not connections held: a pool opens one when a request
needs it and closes it idle, and staging's services held none in most minutes of the day this
was measured. **Their sum is not held to what the instance has** (#433, ruling 82): with no
traffic the instance is overcommitted on purpose, and a shortage is put right when use shows
one. With the job runner's one and the master tool's two the limits add up to 22 against the 19 that
are ours, over by three.
The other logins of #434 B4 come with what uses them.

**What a login may do is its role's.** A role of ours cannot sign in; a login takes its role
inside a transaction and inherits from nothing it is given. The schemas are `account` (the users),
`operator` (the service's own records), `team` (every team table) and `guard` (the guard's
functions), each its role's, and `setup`, the `guard` step's own record. Nobody is given the
schema `public`. One thing is Cloud SQL's and stays: its API puts every service account's login
in the role `cloudsqliamserviceaccount` and refuses to have one taken out; that role is a member
of nothing and is given nothing of ours.

**Two steps of a run, before any service is deployed** (#433, ruling 73), each a Cloud Run job of
the run's own image, under its own login. A run gives the job the image and its command, starts
it, reads the result from the execution itself and copies what the job printed into the build's
log (`run_job` in `cloud/deploy/steps/lib.sh`). A job is never run a second time by itself.

- `guard` holds the roles, the memberships and the schemas to the roles script
  (`cloud/Schema/Roles.cs`). What differs is put right in one transaction. With a script the
  database has not seen (a release changed it) the run goes on. With the script it last saw, a
  role was changed by hand: it is put back, named in the log, and the run fails. It does the same
  for the grants and policies, against the policy script the database last ran
  (`cloud/Schema/Policies.cs`): unchanged, a difference was made by hand and is put back and
  fails the run; changed, the differences are the release's and are left to `migrate`.
- `migrate` is one transaction (#443 K10.5), run whole at every deploy: the policy script; each
  numbered file of `cloud/Schema/migrations/` that the database has not seen; the policy script
  again, which gives a new table everything; then the catalog test (`cloud/Schema/Catalog.cs`).
  The runner wraps each file in two dollar quotes of its own, `$run$` and `$file_` with the
  file's hash: a file that holds either, even in a comment, or makes one where it meets them
  (it begins `run$` or ends `$run`), is refused, naming the file and the quote. All of a release or none. A file that alters tables can meet a transaction in flight, an
  acceptance or a make-team for instance, in a deadlock: the database ends one of the two whole,
  so the person tries again or the deploy is run again.

**The job runner** (#434 B8; slice 7): what the service does on its own, by the hour. A Cloud Run
job, `jobs`, of the run's own image (`jobs/InfernoCloud.Jobs.dll run`), under the account
`jobrunner` and its login, one task, 10 minutes at most, 1 CPU and 512 MiB, never run a second
time by itself (`infra/modules/platform/jobs.tf`). Cloud Scheduler's `jobs-hourly` starts it at
seven minutes past every hour (Asia/Tokyo), by the Cloud Run Admin API's `:run`, as the account
`jobs-scheduler`, which may start that one job and nothing else; a start that fails is not tried
again, the next hour being the retry. Both are behind production's switch. The job is given its
image by the run's `scheduled` step, after the services serve it and after `migrate` has given
its role its grants; until a run has done that it is Google's sample job, which prints and ends and
opens no database, so the hours between the first apply and the first image touch nothing. Run it
by hand with `gcloud run jobs execute jobs --region=asia-northeast1`; what it did is in its
execution's log, one line a kind and one for the purge, which names no team.

- **The sweep of the account tables** (`cloud/Data/SystemSql.cs`): a ceremony or a code an hour
  after it expired or was used; a pass an hour after it expired (an expired pass is refused as an
  unknown one is); a recovery or a change of address used, ended or expired, 48 hours after it was
  made, when neither the account's last 24 hours nor the environment's day counts it; a sign-in
  revoked or past its end over 30 days ago (#615), and then, in the same run, a sign-in's last use
  whose sign-in is gone. One row a statement, each in a transaction of its own, the
  oldest first, at most 5,000 statements of a kind a run and 20,000 of ceremonies (the next run
  takes the rest, and the log says so). Anyone may make a ceremony by `begin`, and its limit (below:
  2 a second and a burst of 20 on each of the two instances) lets 14,440 be made in the hour between
  two runs, so a run takes more than that: a flood held at the limit is bounded at about 30,000 rows
  (a ceremony lives 5 minutes, the hour after it expired, and up to an hour to the next run).
  `SweepTests` holds the run's most above the limit's hour, from `Begins.PerSecond` and
  `Begins.Burst` and the two instances of `sign_in.tf`; the condition is written on the delete too, so that a row that stopped being due
  while the sweep waited for it stays, and a kind is said to be empty only when a statement finds
  nothing due. A statement waits at most 200 ms for a row another transaction holds, against the
  database's one second before it looks for a deadlock: the sweep holds a row only inside the
  statement that deletes it, so in a deadlock with a person's step it is always the sweep that
  gives up. A kind that gives up is logged and left to the next run and does not fail the run (no
  count is kept across runs: the role can write nothing to keep it in); a kind that fails is
  logged, the next kind still runs, and the execution fails. A transaction of the sweep's holds at
  most one row and that row's own ceremonies (a recovery's, by the key's cascade). The runner's
  delete of each kind is on the whole table, none of which has row-level security; a trigger on
  each (`webauthn_ceremony_delete`, `page_pass_delete`, `auth_code_delete`, #702;
  `recovery_delete`, `address_change_delete`, `sign_in_use_delete`, #709; before each row's
  delete) refuses the role any row the sweep would not take, its condition the sweep's own column
  for column, and a null (a ceremony or a code never used) admits nothing; the first three admit
  too a row of a team being purged, the purge's (below), and nothing wider. Every other role is as
  it was, and a recovery's ceremonies, which go with it by the key's cascade, are deleted as the
  tables' owner: a live recovery is refused the runner, and so its ceremony stays. A use that
  holds a row (a ceremony or a code spent, a recovery or a change of address used, a last use
  moved by the guard) makes a runner's delete of it wait, and the trigger then judges the row as
  the use left it: refused; a runner's delete refused first holds nothing, and the use goes on. A
  runner taken over signs nobody out, ends no sitting on the sign-in host, breaks no ceremony,
  recovery or change of address under way and starts no count again; it can make nothing, change
  nothing but the address of an invitation closed a day ago (below), which the clearing does
  anyway, read no hash, open invitation's address or owner of a row, and only the runner's own
  account or its image's pipeline reaches it. (Picking rows with
  `for update skip locked` would need an update right, and one on `used_at` or `expires_at`
  would let a runner taken over make a used or expired row good again; the role is given none.)
- **Sign-ins ended over 30 days ago** (#615), a kind of the sweep: a sign-in revoked (signed out, or
  ended by a recovery or a removal) or past its end, 30 days of 24 hours before, whatever the
  session's time zone. One that only went unused, which the guard refuses 30 days after its last
  use, waits for its end, at most 90 days after it was made, so the runner reads no last use. Its
  last use goes by the next kind in the same run: deleted with the sign-in, the statement would hold
  the sign-in and then wait for the use, where an account's deletion holds the uses and then waits
  for the sign-ins. Nothing holds a key to a sign-in, and a pass is the account's, going by its own
  age. The account's security events still say when it signed in and out. No step clears a
  revocation or moves an end later, so a sign-in due stays due. The runner's delete is on the whole
  table, which has no row-level security; a trigger (`sign_in_delete`, before each row's delete, an
  arm a rule of what the runner may delete) refuses the role any sign-in not ended 30 days ago,
  but one of a team being purged or gone from the registry (the purge's, below), whatever it
  sends, and leaves every other role as it was: a runner taken over signs nobody out of a team
  that is live, marked or suspended. A
  sign-out or an account's deletion that holds a sign-in makes the kind give up after its 200 ms;
  one that comes while the runner holds it waits for it, and finds it gone. The 30 days are one
  constant (`SystemDatabase.SignInKept`) that the statement and the trigger are written with. The
  members page's "Last active" is read from the member's sign-ins to the team, so of a member none
  of whose is left it says "Not active in the last 30 days" (`members.js`, which
  `MembersPageRulesTests` holds to the constant): true of one whose sign-ins the runner deleted,
  each ended that long ago, and of one never signed in, which the page cannot tell apart without the
  rows.
  - **Built without a ruling**, the shorter choice, to be put to the owner: the 30 days, which are
    the logs' (#442 J3); and with them, the members page's words above, which say less than a
    date. The two other ways: keep each account's latest sign-in to each team and delete only the
    others, one dead row a membership, at a harder condition and trigger; or a column on the
    membership for its last activity, written when a sign-in is made, which is a migration.
- **The purge of a team whose 14 days are over** (#433, rulings 107 and 108; `SystemDatabase.PurgeAsync`,
  `SystemSql.cs`), after the sweep and the clearing. The teams due are read (`deleted` with `purge_after` past,
  and `purging` ones a run claimed and did not finish), and each is purged in three steps, each
  one that can be run again:
  1. **The claim**, a transaction: the registry row held (`for update`) and read again, then moved
     from `deleted` to `purging` where it is still `deleted` and due. The registry's trigger allows
     the job runner this one move and nothing else of the row, and writes the team's audit row
     (`team taken for the purge`, by `database role system_role`), the one audit row the role may
     add. From here on nothing restores the team: the restore, purge now, an acceptance and the
     guard refuse it.
  2. **The ledger's entry**, between the two transactions (below, "The ledger"): ids and times,
     uploaded only where no object has its name. The name is the team's and its mark's time
     (`team-purged/TEAM-MARKED.json`), so the same claim has one name however often a run writes
     it: an entry there already (Storage's 412) was written by an earlier run of this claim, and is
     taken as written. A team restored after a recovery of the database and deleted again has a
     mark of another time, and an entry of its own. A ledger that refuses the entry leaves the team
     `purging` and the run failed; the next run writes it.
  3. **The deletion**, a transaction: the registry row held and still `purging`; the account rows
     that name the team (its sign-ins, then every last use whose sign-in is gone, its sign-ins'
     among them, a use having no key to its sign-in; passes, codes and invitations' ceremonies);
     the team's anchor row, exactly one, whose cascade takes every team row (people,
     memberships, support and break-glass ones among them, invitations, audit rows); the event of
     the account that marked it (`team purged`, naming the team by its id), where it still exists;
     and last the registry row, exactly one. The anchor goes before the registry row in the one
     transaction, and a trigger (`operator.team_registry_delete`) refuses the job runner a
     registry row that is not `purging` or whose anchor is still there, so no anchor ever outlives
     its registry row (whose invitations' addresses would then never be cleared). The support
     reader's entries (`operator.support_entry`) and the master tool's actions
     (`operator.operator_action`) are kept: they are the operator's own record of who read which
     team and why, and of what the operator did there, their `team_id` then naming nothing until
     their own ages. A break-glass still live
     (opened, then the team marked and purged now within its hours) ends with the team, by the
     cascade: its live break-glasses are read first, and before the commit each gets its ending
     in the operator's log (below), the entry the operator's `break-glass end` writes, named for
     its membership and a fresh attempt (`break-glass/<membership>-ending-<attempt>.json`), so a
     deletion rolled back after the entry is written writes another when run again. An ending
     the log refuses, or an environment that names no log, rolls the deletion back and fails the
     run; the team stays `purging`. The job runner may not hold a membership, so an operator's own
     end of the same break-glass meanwhile is not waited for: both then wrote an ending.
     Triggers bound the account rows the runner writes: `account.security_event_insert` admits
     its event only as `team purged`, for the account that marked a team being purged, naming
     that team as the purge does; `account.sign_in_delete` has an arm that admits its delete of
     a sign-in whose team is being purged or is gone from the registry, beside #705's of one ended
     over 30 days ago; and `page_pass_delete`, `auth_code_delete` and `webauthn_ceremony_delete`
     each have an arm that admits a row of a team being purged, beside the sweep's (#702), and
     nothing wider. So a runner taken over can neither write an account a made-up event, which
     the account's page shows, nor sign anyone out of, or end a sitting or ceremony of, a team
     that is live, marked or suspended. `sign_in_use_delete` (#709) needs no arm: the uses go
     after their sign-ins, in the same transaction, as uses whose sign-in is gone.
  A run that ends after the claim, or after the entry, leaves the team `purging`; the next run
  goes on from the entry. A team whose row another transaction holds past 200 ms is given up and
  left to the next run, as the sweep does; one whose step fails fails the run, and the next team is
  still purged. Runs never overlap (the job runs one task, and its login has one connection); a
  team found gone once held is counted as kept. The anchor row's policies let the job runner see
  and delete it only while its registry row is `purging`, so a mistake in the runner's statements
  cannot reach a live team, nor one that can still be restored.
  - **A tripwire**: more than 5 teams due in one run is not what owners deleting their teams look
    like. The run then claims none, still finishes those already `purging`, and fails, so the owner
    is mailed (below), and the run's last line names the script that lets them through. Once a
    person has looked, one run by hand takes up to N, from 1 to 100:
    `infra/bootstrap/purge_up_to.sh staging N` (production is refused there until its switch),
    which starts the job with `--purge-up-to=N` under the owner's login and prints what the run
    printed (`purge_up_to_test.sh`, against stand-ins). The next hourly run is back at 5. Nothing in
    the database is changed by hand.
  - **What a member's account keeps**: everything (ruling 59's table: a team's deletion takes the
    team's data, not its members' accounts). A member loses the membership, the sign-ins, passes
    and codes of that team, and nothing else; an account that owned only that team is left with
    no team, and its person can then delete it. Only the account that marked the team is told, by
    its event; none where the operator marked it.
  - **The sweep** removes a sign-in whose team is gone from the registry: one written as the
    purge committed (its membership read before, its row after), which the guard refuses at once.
    A pass, a code or a ceremony so written goes by its age, as any does.
  - **Built without a ruling**, each the safer choice: an account that owned only the purged team
    is kept, with no team; only the account that marked the team gets an event; the tripwire's 5.
  - **Not built yet**: reading the ledger back after a recovery of the database (the replay, and
    a "team kept" entry to answer a mistaken purge); the account and member entries of the
    ledger.
  - Tested on a real PostgreSQL 18, under the runner's own login: three teams (one due, one marked
    with its days running, one live, and a member of both the due and the live one) with every row
    of every table read before and after, the difference held to exactly the due team's rows and
    the one event; each step broken once, inside the claim, after it, at the ledger, after the
    entry and inside the deletion (its sign-ins gone, their uses not yet; and its anchor gone),
    the next run finishing with one entry (an entry written finds Storage's 412 and goes on; a
    claim with none writes it once); the tripwire; no ledger; a
    break-glass still live, its ending in the operator's log as the operator's own, the log
    refusing it once, and no log; the runner's refusals (a made-up security event among them,
    and a sign-in of a team live or marked); each arm, a pass, a code, a ceremony and a sign-in
    of a team being purged deleted by the runner's bare delete and the same of a live or marked
    team refused; and, with real concurrency in both orders, the claim
    against a restore, against an acceptance (one begun while the team was live) and against a
    break-glass's opening, an acceptance before the mark whose member the purge then takes,
    leaving the account, and an opening before the mark, whose ending the purge logs; and the
    deletion against the guard's touch of a last use (touch first, the purge gives up, also where
    the touch's transaction then asks for the sign-in, and the next run finishes; the deletion
    first, the touch does not wait), against a sign-in being made, which it neither waits for
    nor takes the use of, and against the deletion of a member's account, whose order (uses, then
    sign-ins) is the purge's reversed: either first, the deletion ends, the purge gives up after
    its longest wait, never a deadlock reaching the person, and the next run finishes.
- **When it stops, the owner is mailed** (`infra/modules/platform/runner_alert.tf`, behind the
  switch): once when an execution fails, and once when none has finished for three and a half
  hours. The mail's channel is made by hand, once ("Made once by hand", step 6).
- **The clearing of closed invitations' addresses**, after the sweep: an invitation not accepted,
  revoked or expired, and made over 25 hours ago, loses its address (#443 K3.3). Nothing reads the
  address of one that is not pending but the address's count, which is of the last 24 hours
  (`Invitations.cs`; the hour more allows for the sign-in service's clock against the database's);
  the team's and the environment's days count rows whatever their address, the members page lists
  pending ones alone, and an invitation's audit rows never held its address. The statement check
  holds a statement on a team table to its team, so the clearing goes through the registry's ids
  (the runner now learns the id of every team, and of the registry nothing else: no name or state,
  and it locks no row of it) and clears each team's closed invitations in one update, in a
  transaction of its own. The runner cannot read an address, not even of a closed invitation:
  `system_role`'s own policies on `team.invitation` show it only such invitations and let it set
  nothing but a null address, and the update's policy (`system_clear`) leaves out those cleared
  already, so they are not written again (a policy's expression needs no right on the columns it
  names). That policy is all that keeps an open invitation from an update that names no column of
  the row, which needs no right to read it; a test sends one. The condition is written on the
  update too, so that an invitation accepted while it waited is left as the acceptance left it. A
  transaction holds the team's closed invitations (the table has no trigger, and an address is in
  no key) and waits at most 200 ms for any: a revocation, an acceptance or the deletion of the
  person one names that holds it, begun while it was open, decides. A team given up, or whose
  update fails, is left to the next run and its next team still cleared; the log counts the teams
  by how they ended (finished, given up, failed) and names none, and a team that failed fails the
  run. A run sends one update a team and no more, and none counts to the sweep's 5,000: a team
  makes at most ten invitations a day, so what one update holds is bounded by that.
- **The deletion of audit entries past their 180 days**, after the clearing: an entry of
  `team.audit_outbox` written over 180 days ago, by the database's own clock, is deleted, so that
  the audit log keeps its 180 days (#433, ruling 39) and an address a change of address wrote
  (ruling 100) goes with its entry, after its account is deleted too (#643). Team by team as the
  clearing goes, with the same wait, counts and failure: a delete takes at most 1,000 of the
  team's entries, in a transaction of its own, and is sent again while it takes 1,000, at most 20
  times a team in a run, so that a backlog never meets the runner's 30 seconds a statement; a team
  left at its 20 is counted ("at the most") and its rest is the next run's, and the teams after it
  are still done. The runner reads of an entry its team, its id (by which a delete takes its
  1,000) and its time, and nothing it says, and its own policies on the table (`system_read`,
  `system_delete`) show it and let it delete only the entries past their 180 days: the delete's
  policy is all that keeps a younger entry from a delete that names no column, and a test sends
  one. An entry's time is the database's own: the roles that add entries (the web server's, the
  sign-in service's and the guard's) may insert every column but `at`, which its default writes,
  so none can backdate an entry into the deletion or postdate one past its 180 days (a test sends
  each one's); the insert of the whole table they were given before is taken back by the policy
  script. A trigger or a step that adds an entry names its columns and never `at`. No step
  updates or deletes an entry, and an entry being added is no row the delete takes, so the delete
  and any step that writes an entry never wait for each other; only another delete of the same
  entries does. The runner runs every hour, so a delete takes the entries that passed their 180
  days since the run before, and it finds the team's entries by the key's team: no index on the
  time is kept, and none is counted to the sweep's 5,000.
- **The deletion of the support reader's entries past their 180 days** (#678), after the audit
  entries': an entry of `operator.support_entry` whose hour ended over 180 days ago, by the
  database's own clock, a day being 24 hours whatever the session's time zone, is deleted. An
  entry holds the reader's login, a person's address, and the reason given, which may name a
  team's people; 180 days is the audit log's, and the team's audit row of the same entry (which
  says a support reader and the reason, never who) goes then too. No ruling gives the entries a
  time: 180 days, and the deletion of the entries alone and not of anything else the reader
  leaves, are the choices made here. The runner is given nothing on the table: it runs one
  function of the guard's, `guard.support_forget()`, which runs as the guard's owner, deletes
  every such entry in one statement, of every team, a purged team's among them (an entry's team
  is a bare id), and answers how many; the age is fixed in its body, it takes no argument, and
  its search path is fixed like every function of ours. The runner calls it as the web server
  enters the guard, by the way in (`Transaction.WayInAsync`), whose texts are listed and held
  exactly by the statement check's test of the data layer's doors: the check refuses a function
  of ours in a statement, and makes no exception for this one. A test runs it in zones of both
  hemispheres, an entry half an hour either side of 180 days. In one transaction with the same
  wait, count and failure as the other kinds. The guard reads a login's latest entry, live for an
  hour, and never one ended 180 days ago while the reader is in; adding an entry and reading one
  take no lock the deletion takes, so they never wait for each other; only another deletion does.
  For it `guard_owner` may delete the entries, on the whole table: the age is the function's
  alone. A held guard login gains nothing by that right: the one login that takes `guard_owner`
  is the `migrate` step's, which takes `migrator` too, the table's owner, and could delete any
  entry already. What the right does change is what the guard's functions can do as their owner:
  a test holds that no other function `guard_owner` owns deletes anything, and none of them
  runs a statement it builds, so the deletion is the only way in, and the support reader, the
  web server and the sign-in service cannot run it.
- **The deletion of the operator's records past their ages** (#674), after the support reader's entries': in
  `operator`, by the database's own clock, a day being 24 hours whatever the session's time zone,
  an action's address and owner's name go a day after its approval, or, never approved, a day
  after its touch expired (an approved action starts within the hour or is ended refused, and
  one that started cleared its address as it ended); an action never approved goes 180 days after
  its touch expired, and any other 180 days after its latest time (approved, started or ended);
  a ceremony and an enrolment go a day after they expired, used or not; a session 180 days after
  it expired, which is never more than ten minutes after it ended. Of every operator, a removed one's among them. The ages are
  choices made here ("The operator's actions", "Built without a ruling"). The runner is given
  nothing on these tables: it runs one function of the guard's, `guard.operator_forget()`, which
  runs as the guard's owner, deletes in one call, and answers how many rows went; the ages are
  fixed in its body, it takes no argument, and its search path is fixed like every function of
  ours. The runner calls it as the web server enters the guard, by the way in
  (`Transaction.WayInAsync`), whose texts are listed and held exactly by the statement check's
  test of the data layer's doors: the check refuses a function of ours in a statement, and makes
  no exception for this one. A test runs it in zones of both hemispheres, a row half an hour
  either side of its age. In one transaction with the same wait, count and failure as the other
  kinds. Two steps write rows it deletes, and it takes the tables in their order, so that neither
  waits for it crosswise: the operator-action command, which takes an approved action past its
  hour, ends it and deletes its address, so the actions go before the addresses (those of the
  actions deleted go with them by the cascade, counted); the master tool's enrolment that
  replaces an operator's keys, which ends the operator's sessions and closes its enrolments, so
  the sessions go before the enrolments. A step holding a row first, the run gives up at its
  200 ms and the next run takes what is due; the run holding it first, the step waits for its
  commit and finds it gone (`OperatorAgeLockTests`). The ceremonies go before the sessions,
  enrolments and approving ceremonies they hang on; one that comes due a few minutes after the
  row it hangs on goes with it by the cascade, early and uncounted. For it `guard_owner` may read the times that make
  a row due (and an address's action) and delete, on the whole of the five tables: the ages are
  the function's alone. A held guard login gains nothing by those rights: the one login that
  takes `guard_owner` is the `migrate` step's, which takes `migrator` too, the tables' owner.
  What they do change is what the guard's functions can do as their owner: a test holds that no
  other function `guard_owner` owns deletes from those tables, and none of them runs a statement
  it builds, so the deletion is the only way in, and the web server, the support reader, the
  sign-in service and the master tool cannot run it.
- **What it costs**, from Google's pages as read on 2026-12-16, per environment: 720 runs a month
  of a minute each (Cloud Run bills a job's task by the 100 ms with a minimum of one minute) is
  43,200 vCPU-seconds and 21,600 GiB-seconds, inside the free tier of 240,000 vCPU-seconds and
  450,000 GiB-seconds a month per billing account, and about $0.82 a month beyond it at Tier 1
  ($0.000018 a vCPU-second, $0.000002 a GiB-second;
  `https://cloud.google.com/run/pricing`). Cloud Scheduler is $0.10 a job a month, with three
  jobs free per billing account (`https://cloud.google.com/scheduler/pricing`).
- **Not yet**: the purge of what an account leaves when it is deleted, and reading the ledger
  back after a recovery; each comes with its own piece and its own grants. Nor the export of the
  audit log to long-term storage, each team's BigQuery dataset (#434 B10; #443 K4): until it is
  built the outbox is the log's only copy, and an entry is gone for good at 180
  days.

**Two scripts and a test.** A script is a list of rules, each a query that answers the statements
that would make it hold, so a run changes only what differs and lists each change. The roles
script is the `guard` step's. The policy script (`cloud/Schema/Policies.cs`) is every grant,
policy, function and trigger, each written as the role that owns the thing: a migration file holds
tables and nothing else, and a table a file makes is given all of it by the script's second pass,
with no line written for it. The scripts give and put back; they take away two kinds of thing: a
function of ours that is no longer on the list (a release that changes a function's arguments
leaves the old one behind), and a right on a whole table or a column that an earlier release gave
and the policy script names as withdrawn (`Policies.Withdrawn`), which it takes back before it
gives the columns that are still given: the sign-in service's update of a whole account, and of
an account's birth date and country, which no step changes once declared, and its update of a
whole membership and of a whole sign-in (a membership's role, scope and consent and a sign-in's
end are given again). The catalog test reads the database as the release leaves it and
holds it to exact lists: a role that is not ours or the instance's, a superuser beside the
instance's own, a login holding a role it is not listed with, a schema or a grant on one, a right
on the database beside connecting for each login, a table that is neither in `team` nor on the table
list, a table that is not its schema's owner's, a view, a function or a right to run one, a
default right, a right on any table or column, a policy, a trigger, a trigger that is switched off
(PostgreSQL's own, which do a key's cascade, included), a rewrite rule; and of every team table
that it carries `team_id`, is keyed `(team_id, id)`, has no unique key, exclusion constraint or
foreign key that leaves `team_id` out, and hangs from the team's anchor row by an enforced key
with cascade. It puts nothing right: a finding fails `migrate`, the release is not committed, and
the log names each.

**The snapshot** (#443 K10.4, K10.5; `cloud/Snapshot/`): two committed texts, so that a pull
request that changes a table or a statement shows the change as a plain diff. `schema.txt` is every
table of our schemas as a database migrated from empty reports it: its columns in order, with type,
nullability and default; its constraints, and the indexes no constraint owns, as PostgreSQL writes
them back (grants, policies, functions and triggers are the policy script's and are not in it).
`statements.txt` is every statement of the build by name: its file, each argument with the type the
data layer sends it as, each column its row answers with the type the database describes, and its
text. A table or a statement starts a line and what it holds is indented under it, a line for each
column, constraint, argument or line of text; both are sorted and hold no object id, version or
time, so they are the same from any server. The tests (`SnapshotTests`) fail while either differs
from what the migrations and the build make, and print the lines that differ under the table or the
statement each belongs to: run `just cloud-snapshot`, read what it changed, and commit it with the
change that moved it. Neither is edited by hand. `statements.txt` holds what planning a statement
needs, so the last release's statements can be planned against a newer schema from the file as it
stands at the release's tag, without building that commit.

**The additive gate** (#443 K10.5; `cloud/deploy/github/additive.sh`, run on every pull request by
`build-cloud.yml`): a release only adds to the schema, so that the release before it runs on the
schema this one leaves (staging's old server while a deploy rolls out, production's from a merge to
the next release) and traffic can go back to it. It sets `schema.txt` at the pull request beside the
same file at the pull request's base and at the latest published release, which production runs
(`latest_release.sh` asks GitHub: never a draft, a pre-release or a tag no release was published
for; none where GitHub answers 404, and any other answer fails the job). It is plain text, with no
database and no build; a side with no `schema.txt`, as a release made before the snapshot, passes
and the gate says so. On a table the base has, it refuses a table, column, constraint or
index gone; a column's type changed (a narrowed one, a collation); a default changed, given or taken
away; a column that may now be null, or may no longer be; a new column that is not null with no
default, or whose default is not a constant (a quoted literal, a number, a boolean: a function, even
`now()`, is refused, as the gate cannot tell one that rewrites the table); a new generated or
identity column; a new unique index or a changed index; and a new or changed constraint. On a new
table, it refuses a foreign key to a table the base has whose `ON DELETE` neither deletes nor clears
its rows: the release before would be refused a deletion it makes freely. A new table, a new column
that may be null or has a constant default, and a plain index pass. A new or changed constraint,
such a foreign key, and a new unique index (as a rule for some rows only, `unique … where`, has to
be) pass with a line of their own in a migration file the base does not have, which names the
constraint or the index and says why the release before writes no row it refuses:

```sql
-- additive gate: account.credential.credential_label_shape: the release before this one writes no label.
```

The gate prints the line beside what it lets through, and the review reads it. A line lets that one
constraint or index through and nothing else. Nothing else is let through: a changed or dropped
index, and a filled column made not null, are refused with no line to pass them; how a filled column
is made not null is open. A line not of that form, a second line for one name, or a line that names
nothing the gate refuses against any base, is refused itself; a line one base needs is not refused
against another (a release cut before a file landed needs that file's lines, which a later file
carries). Every file in the migrations folder must be named as `MigrationFile` reads one (four digits, an
underscore, lower-case words, `.sql`) and be no symbolic link, or it is refused. The gate reads tables, columns,
constraints and indexes, and nothing of triggers, functions, policies or grants, which
`schema.txt` does not hold: those stay with review. The gate that runs is the pull request's own
copy, so a change to a gate is held by review alone. `just cloud-additive [REV]` runs it at a desk
against master or the revision named.

**The last release's statements** (#443 K10.4, K10.5; `cloud/Tests/LastReleaseStatementsTests.cs`,
among the tests): every statement of a release before this one, read from its `statements.txt`, is
described, prepared and given its generic plan on the schema this commit's migrations make, with
each argument typed as the file says, and must answer a row of the same columns with the same
types. It is planned as the role the data layer sends it under, by its file (`signin_role` for the
sign-in service's, `team_role` for the web server's; a file with no known role is refused), so that
a right on a table or a column the release used and this one takes away is refused: planning checks
rights, preparing does not. Nothing is run. On a pull request `build-cloud.yml` names its base and
the latest published release, on master the release alone, in `INFERNO_RELEASED_STATEMENTS`
(`NAME=FOLDER;…`, each folder a checkout holding `cloud/Snapshot`); a release with no
`statements.txt`, as one made before the snapshot, passes, and the step says so. Unset at a desk,
the build's own file is planned; unset on GitHub Actions, the test fails. A file not as the snapshot
writes it is refused, not read in part. It finds a column or table renamed or dropped, a type
changed on a column a row answers, the key an `ON CONFLICT` names taken away, and a right taken
back. It does not see a type narrowed on a column a statement only writes, a new column that is not
null with no default, a default computed for every row, or a check that refuses what a statement
writes; the additive gate refuses the schema changes among these that it can read. What neither gate
sees is a trigger, a function or a policy on an existing table: those stay with review.

**The text gate** (#443 K10.5; `MigrationTextTests`): a migration file makes and alters tables and
changes no row; a change to data runs as a job after the deploy, team by team. The test splits each
shipped file into statements as PostgreSQL's lexer does, at semicolons outside strings, quoted
names, dollar quotes and comments, and refuses a statement that does not begin `create table`,
`create index`, `create unique index`, `alter table` or `comment on` (a `do` block, a `select`,
`set`, `lock`, `truncate` or `analyze`, which start no command PostgreSQL's event triggers see,
among them). It refuses what it does not read rather than learning it: a carriage return or another
control character but a line feed and a tab, anywhere (PostgreSQL ends a line comment at a carriage
return); a character beyond ASCII outside a string, a quoted name and a comment (PostgreSQL reads it
as part of a name, and a dollar sign after it as more of the name); an `E''` string, a `U&''` string
or a `U&""` name, which take escapes; a backslash in any other string, an escape where
`standard_conforming_strings` is off; a line of psql's beginning with a backslash; and a string, a
comment or a dollar quote left open. It then runs the file as the runner runs it, as the migrator's
login and role inside a block, under event triggers and functions of the superuser's that the file
cannot reach, on the database the files before it made, with rows in every table they made (the test
writes them: a file that makes a table adds its rows to the test's `Seeds`, or the test stops), in a
transaction it rolls back. It refuses a file whose statements and the commands an event trigger sees
start differ in number, order or kind, each allowed statement starting exactly one; any command but
`CREATE TABLE`, `ALTER TABLE`, `CREATE INDEX` and `COMMENT` (a drop, a function, a view, a grant, a
policy, a type, a table made from a query); a table PostgreSQL writes again whole, as a default
computed per row or a changed type does; a change to a table's rows, by a hash of every table's rows
over the columns it had before the file, which a dropped column changes too; rows left in a table
the file makes; and any row the file inserted, updated or deleted, as PostgreSQL counts them for the
transaction, which an insert undone by a delete does not escape. Row-level security un-forced and a
trigger switched off carry the tag `ALTER TABLE`: the policy script forces row-level security again
on each pass of `migrate`, and the catalog test refuses a trigger switched off. A file can tell that
it runs under the gate (by its schema, say) and act otherwise in a deploy: what such a file does is
caught only by the reading of its text, which is why that reading refuses what it is not sure of.

**The first tables** (`cloud/Schema/migrations/0001_people_and_access.sql`; #443 K3.1 to K3.3):
what the guard reads to admit a request to a team, and what a way in rests on.

| Table | Holds |
|---|---|
| `account.user_account` | a user: one account per address, kept lower-case. Its birth date, from which 13, 16 and 18 are worked out, and its country of residence, two upper-case letters of ISO 3166-1 (`0006`): asked when an invitation is accepted. A birth date is 1900-01-01 or later. An account made before the column has none until it is given one |
| `account.sign_in` | one user signed in to one team, found by the SHA-256 of its token; the token itself is never in the database. Kept until 30 days after it ended, revoked or past its end: the job runner deletes it then (below), and a trigger (`sign_in_delete`) refuses the runner any other but one of a team being purged or gone (the purge's) |
| `account.sign_in_use` | a sign-in's last use, in a row of its own with no key to the sign-in, so that a request held open does not keep the sign-in from being ended |
| `operator.team` | the registry of teams, with the status the guard reads, which names each status it admits: `active`, to every member; `deleted` with its 14 days running, to a support membership alone, read-only (ruling 109); no other. A team its owner deletes is `deleted`, with its mark (`0010`): when, when its 14 days end (`purge_after`, after which it cannot be restored) and by whom, a plain id; `purging` once it is taken for the purge. The three are set together with either status and empty with any other, and how a mark moves is held by a trigger ("A team being deleted" below) |
| `team.team` | the anchor: one row per team, which every row of the team points at with cascade. Deleting it is the purge of the team's rows |
| `team.person` | the team's record of someone, with the name the team wrote |
| `team.membership` | the link from a person to an account, with the role. One owner per team by an index, exactly one while the team has members by a trigger at commit; a support membership has one shape (a viewer of the whole team, for a reason, for 72 hours at most) by a check. For a member under 16, the guardian's consent as the invitation carried it: when it was confirmed and the person who confirmed it, a plain id (`0006`; below), kept on the row because the audit log keeps 180 days; one that names who names when. An owner's carries none, so a hand-over to a member clears it. An admin's is never scoped (`0007`; #433, ruling 103) |
| `team.audit_outbox` | audit entries, written in the transaction of what they record. Every write to a membership leaves one, by a trigger, naming who acted (below). It names the membership's account and its person by id, so that the members page's log names whom a removed membership was of (the person stays in the team; an entry written before the person was named reads "a former member"). It tells a guardian's consent, when and by whom, so that one given and one lost are both in the log. Kept 180 days: the job runner deletes an entry written before that (below), and nothing copies one anywhere yet |
| `team.invitation` | a pending membership, addressed to an email address and found by the SHA-256 of its link's token. Single use; accepting it clears the address. Deleting the person it names leaves it naming none (`0003`). The person of the team who invited, a plain id (below); only an owner's names none, as `make-team`'s does, so one with none is the operator's. When it was revoked, never with when it was accepted: a revoked one is not pending, and is neither opened nor accepted nor counted as holding its address (no check asks it to lose its address, which, kept, still counts against the address's day, until the job runner clears it 25 hours after the invitation was made). Whether it makes a scoped member; when whoever invited confirmed a guardian's consent; both are carried to the membership ("Who may join" below). An owner's is never scoped and carries no consent, and an admin's is never scoped (`0007`). Counted by team and by address over a day, by an index on each with the time it was made (`0006`) |
| `account.credential` | a passkey: what the passkey library reads back. At most ten a user, each in a place of its own from 1 to 10, so the cap is the database's. The name its user gave it, or none (`label`, `0009`): trimmed, 1 to 60 characters, no control or format character |
| `account.webauthn_ceremony` | the passkey library's state between the options it hands a page and the answer the page brings back; single use; bound to an invitation where it enrols by one, or accepts one with an account that exists; bound to an account, and to nothing else, where it adds a passkey to it (`user_id`, `0009`) |
| `account.page_pass` | the sign-in host's pass, by its hash: for an account, and for a team if it names one. A row is never changed: picking a team makes a second pass, which ends when the first does |
| `account.auth_code` | the one-time code of the redirect from the sign-in host, by its hash, with the PKCE challenge as its 32 bytes (so the one method is S256) |
| `account.user_security_event` | what happened to an account, shown to its user |
| `account.recovery` | a recovery's link (`0004`), found by the SHA-256 of its token and holding no address (the address is the account's). Used once, or ended unused when a later one of the account is made or used; never both. A ceremony is bound to at most one of an invitation and a recovery (`webauthn_ceremony.recovery_id`) |
| `account.address_change` | a change of address asked for (`0005`), found by the SHA-256 of its link's token. It holds the new address, or none: an ask for an address that cannot be had is a row with no address, ended at once, so that every ask is written and counted alike. Used once, or ended unused; never both |

A released file is never edited, so what it freezes is the keys and the checks. A value whose
list may still grow (a status, a kind) has no check, and the guard admits one value of it. Held
back until something uses them: a team's plan and limits, a person's `minor`
flag; and of slice 4's tables (`0003`) a passkey's attestation data (which cannot be had later
for a passkey enrolled before it is kept; attestation is deferred by ruling) and a code's return
address. A birth date's floor is a constant; no check holds it to
the past: that depends on the clock and its time zone, and the sign-in service's own 13 years is
the stricter rule. A used or expired ceremony, pass or code is removed by the job runner's sweep
(below), and the address of an invitation revoked or expired is cleared by its clearing 25 hours
after the invitation was made.

Who invited and who confirmed a guardian's consent are plain ids with no key, as the audit log's
actor and target are: with a key, the web server's deletion of the person would rewrite the row,
erasing who confirmed a consent and writing the membership's audit entry in the web server's
transaction. The sign-in service alone writes either. What that costs: the database does not hold
either id to a person of the team, so the sign-in service takes it from the acting account's own
membership in that team, read in the same transaction and never from a request; and a deleted
person's id stays on the row, naming nothing, which a check for dangling ids must not report.

**The guard** (#443 K10.3; `cloud/Schema/Functions.cs`). The web server names no team. A request
is a transaction that takes `team_role` and calls `guard.enter` with the hash of the user's
token; the guard finds the sign-in, the membership and the team's status, and keeps the hash for
the transaction, stamped with the transaction's start. A sign-in stands while it is not revoked,
not past its end (90 days at most) and was last used within 30 days; its membership while it has
not ended and its person is not removed, which is how the sign-in service reads a live membership
when it makes a sign-in; its team while it is active. The last use is moved at most once a day and
only by a transaction that writes, so **a signed-in request is a read-write transaction**, and the
30 days are in effect 29 to 30. The web server writes a person's removal, so a taken-over server
can shut a member of its own team out, the owner among them; it can never admit one, which is
what ruling 65 holds (memberships are the sign-in service's alone to write). `guard.team_name()`
answers the registry's name of the team entered, which the web server cannot read itself, and
nothing without an entry. Every team table's policy is
`team_id = (select guard.team_id())`, which resolves the kept hash again at each statement: a
sign-in revoked, a member removed or a team suspended while a request runs is seen at the
request's next statement, and from then it sees and writes nothing. Refused, a request sees
nothing. So does one that never entered, one at another isolation level than READ COMMITTED
(refused at entry, and admitted to no row by the policies whatever it wrote: it would go on
seeing an ended sign-in), and one that wrote the kept value itself without a good token. The guard's functions run with their owner's rights, are PL/pgSQL
with a fixed search path, and can be run only by the roles each names; a function its owner
makes can be run by nobody until the script says who.

| Role | May |
|---|---|
| `team_role` (the web server) | run `guard.enter`, `guard.team_id` and `guard.team_name`. Inside a team: read every team table, but never a token's hash (an invitation's is withheld by a column grant); add, change and delete rows of the ordinary ones, never a row's `team_id`; add to the audit outbox, every column but when an entry was written. It reads memberships, invitations and the anchor row and writes none of them. Nothing in `account` or `operator` |
| `signin_role` (the sign-in service) | the accounts and their sign-ins, of an account changing two columns only (the address and when it was verified; the birth date and the country are written when the account is made, and never changed), and of a sign-in one (when it was ended); read and add to the registry. In every team: memberships, which are its alone to write (#433, ruling 65), of one changing its role, its scope and a guardian's consent only (whose it is, its team, its person, and a support membership's reason, mark and end are written when it is made, so that no statement moves a membership to another account); invitations, which are its alone too (it adds one, closes one by its two columns, and revokes one by a third), but for the address of one closed over 25 hours ago, which the job runner clears; read and add people; read and add anchor rows; add audit entries, every column but when one was written, and read them, column by column, for the members page's log. In `account`, per step and no more: passkeys (add; move the counter and the last use; name), ceremonies and codes (add; mark used), passes (add, never change), security events (add; read, for the account's own page), recoveries and changes of address (add; mark used or ended). It deletes there in four steps only: a recovery, the account's passkeys and passes; a removal of one of the account's passkeys, that passkey and the account's passes; a member's removal, their passes for that team; an account's deletion, its sign-ins' last uses and then the account, its other rows going with it by cascade. It cannot enter a team |
| `system_role` (the job runner) | the sweep, in `account`: delete ceremonies, passes, codes, recoveries, changes of address and sign-ins' last uses, reading of each only the columns the sweep tests (its id and the times that make it due; a last use's sign-in id), and read a sign-in's id and team (to find a last use whose sign-in is gone, and a sign-in whose team is gone). Of each it deletes only those the sweep takes, and of ceremonies, passes and codes also those of a team being purged: the right is on the whole table, and a trigger on each (`webauthn_ceremony_delete`, `page_pass_delete`, `auth_code_delete`, `recovery_delete`, `address_change_delete`, `sign_in_use_delete`) refuses the role any other, as the tables have no row-level security. Delete a sign-in revoked or past its end over 30 days ago, reading of it its id, when it was revoked and when it ends, or one of a team being purged or gone from the registry: the right is on the whole table, and a trigger (`sign_in_delete`) refuses the role any other sign-in, as the table has no row-level security; never its account, hash or last use. The clearing, in `team`: read and clear the address of an invitation, and see only those not accepted, revoked or expired, and made over 25 hours ago, by its own policies (`system_read`, and `system_clear`, which lets it write nothing but a null address); of those it reads the times that say so and the team, and never the address, the id, the token's hash, the role, the person or who invited: it clears an address it cannot read, its update's policy leaving out those cleared already. The deletion of old audit entries, in `team` too: delete an audit entry written over 180 days ago, and see only those, by its own policies (`system_read`, `system_delete`), reading of each its team, its id and when it was written and nothing it says, who acted or on what. In `operator`, the clearing and that deletion go through the registry's ids. In `guard`: run `guard.support_forget`, which deletes the support reader's entries whose hour ended over 180 days ago, and `guard.operator_forget`, which deletes the operator's records past their ages; nothing on the entries or the records themselves, not even to read one. The purge: read the registry's ids, statuses and marks, never a name; hold a row and move it from `deleted` to `purging` (the one move its trigger allows the role), and delete one that is `purging` and whose anchor is gone; see and delete an anchor row only while its registry row is `purging`; add the claim's audit row and no other, by the columns its trigger names, never the row's time; while the registry row is `purging`, read the team's memberships (their team, id, person, account, whether by the operator, and end) and people (their team, id and person on the support list), to write each live break-glass's ending; delete a team's sign-ins, passes, codes and ceremonies by its `team_id`, and after its sign-ins every last use whose sign-in is gone; read an account's id and add its `team purged` event, the one event it may add (`account.security_event_insert` refuses it any other kind, account or team). No hash, address or owner of a row is read; no passkey, role, reason, name, team row written but the anchor and a cleared address, support entry, other record of the operator's or other function of the guard's |
| `master_role` (the master tool) | in `operator` alone: its own five tables (`operator_account`, `operator_credential`, `operator_enrolment`, `operator_session`, `operator_ceremony`), adding rows; of an account, the update right on `removed_at` alone, which no statement uses yet but which a row lock asks for (a step holds the account first); of a key, moving its counter and last use, and deleting it (an enrolment that replaces the keys); of an enrolment, a session and a ceremony, marking it used or ended and nothing else. Reads the registry (`operator.team`). Nothing in `account` or `team`, no function of the guard's |
| `guard_owner` | owns the guard's functions: reads sign-ins, their last use, memberships, their persons and the registry, moves a sign-in's last use (at most once a day, never waiting for a row); adds and reads the support reader's entries, and deletes those past their 180 days (`guard.support_forget`); adds a team's audit entry when the reader enters, every column but when it was written; reads the times of the operator's actions, ceremonies, enrolments and sessions (and an address's action) and deletes those past their ages (`guard.operator_forget`). These are the two functions of its own that delete, each on its own tables: the right is on the whole tables |
| `migrator` | owns the tables. Row-level security is forced on it like on anyone; its policy sees every row |

**Who acted** (#433, ruling 90). A membership's audit row, which the trigger writes, names the
actor the transaction named to the database: `person` and the acting member's person in that
team (authorship in a team is by person, never by account), `user` and the account for an
account's own step (accepting an invitation, its deletion), `operator` with no id
for the operator's commands (`cloud/Data/Actor.cs` lists the kinds; the rows a statement writes
itself, a recovery's and a change of address's, name theirs from the same list). The data layer
names it by one constant text with the kind and the id as parameters,
`select set_config('audit.actor_kind', @kind, true), set_config('audit.actor_id', @id, true)`,
local to the transaction, so that it ends with the transaction (committed, rolled back or
abandoned) and a pooled connection hands nothing to the next one; it is the one door of the
statement check's list that is there by this ruling. It is named at the start, or, where the
transaction learns the actor from what it reads (an invitation accepted: the account is the
passkey's), as soon as it knows it, and once. A transaction that named none gets the role that
wrote (`database role signin_role`, `database role migrator`), so that a change made outside the
services never looks like a person's. The trigger takes the two settings only where the role
writing is the sign-in service's: a write by any other role gets that role and no actor id,
whatever the transaction set, since any login can set a setting. A step cannot write a membership without naming the actor:
a membership's statement is a `MembershipWrite`, which the data layer refuses to send in a
transaction that has named none, and the statement check refuses a plain statement whose plan
writes `team.membership` (and a `MembershipWrite` that writes none).

**Making a team** (#434 B9; slice 4). A team is made by `make-team`, never by a request: a
command of the sign-in service's own code, run as the Cloud Run job `make-team` under the sign-in
service's account and database login (`modules/platform/sign_in.tf`, behind the switch; the
module's `commands` output lists the commands an environment has).

```bash
infra/bootstrap/make_team.sh staging "TEAM" "OWNER NAME" ADDRESS
```

- Under the operator's `gcloud` login (the project's Owner), the script starts the job with those
  arguments, waits, and prints what the job said, with the address masked. The address is never
  in the repository; it stays in the job's execution record (accepted, #434 B9).
- In one transaction: the registry row, the anchor row, the owner's person, the owner's
  invitation (seven days; only the SHA-256 of its token is stored) and the team's audit row
  (`operator`, `team made`). Stopped anywhere it leaves nothing.
- An address that has an account, or that another team has invited, is invited all the same
  (#433, ruling 97): an account accepts with its own passkey ("Accepting with an account" below).
  Two runs at once for one address both invite it, and each invitation is accepted on its own.
  The owner's invitation counts towards the environment's day of invitations and the address's
  three in 24 hours as a member's does ("The members page" below): at either, nothing is made.
  A member's invitation from the members page can likewise be made while a member's change of
  address to that address is confirmed: neither step locks the other, and no lock or test is
  kept for it. The invitation is then dead while that member has the address, since their
  account has a membership of the team, and does no harm: if it is ever accepted later, it makes
  the person it names, whom the inviter meant.
- **The command mails the owner's invitation, before its transaction commits** ("Mail" below).
  The link is `<web app>/invited#<team id>.<token>`, built from the compiled table's web origin
  ("Enrolling by invitation" below), and is in the message alone: no
  line of the command, the job or the script holds it or its token (until 2026-12-12, while
  mail was being proved, staging's job wrote it to its log). The token is after `#`, so it
  reaches no server's log. A send that fails rolls the team back and nothing is made. A commit
  that fails after the send leaves a mailed link that opens nothing, and the command says so
  with the mail service's id of the message; the link cannot be sent again, since only its
  token's hash is kept, so the command is run again.
- It refuses before it opens the database where it was told no environment or no mail key
  (`MAIL_KEY_SECRET`), saying which. The script refuses production before it calls Google:
  production's switch is off.

**Mail** (#434, slice 5; #433, ruling 84). Account mail (an invitation; later a recovery link
and a change of address) is sent through Resend, a vendor that only sends: there is no mailbox,
and nothing of ours can read one.

| | |
|---|---|
| The sender | `noreply@` on the environment's web app's host: `staging.inferno.racing` in staging, `inferno.racing` in production (`cloud/Service/Deployment.cs`). Plain text only, with `Auto-Submitted: auto-generated`; a team's and a person's names are in the body and never in a header |
| The key | one for each environment, of Resend's kind "sending access" and restricted to that environment's domain: it can send as that domain and do nothing else, so staging's key cannot send as production. **It is the one secret the system stores** |
| Where the key is | Secret Manager, in the environment's project: the secret `resend-api-key`, whose container OpenTofu declares with no version (a version there would put the value in the state). Of the services' accounts only the sign-in service's may read it, by a grant on that secret alone; the project's Owner (the owner's login, and the pipeline) can read any secret of the project. The owner adds the value by hand (`infra/bootstrap/mail_key.sh`); it is never in the repository, the state, an environment variable, a job's arguments or a log |
| What a program is told | the secret's name, `MAIL_KEY_SECRET`, with the database's settings: the sign-in service's revisions by the deploy step, its two jobs by OpenTofu, the web server never. The sender reads the latest version at its first send, keeps it in memory, and reads it again when Resend refuses the key it holds, so a new key needs no deploy |
| Limits | Resend's free plan: 100 messages a day (a UTC day) and 3,000 a month, for staging and production together; over it a send is refused (429) and nothing is queued. Resend keeps each message's body and metadata for 30 days |
| Each environment's day | `cloud/SignIn/MailDay.cs` (#433, rulings 84 and 98), each kind counted in the UTC day: production 40 recoveries (20 past an address's first link of its 24 hours), 5 changes of address with their 5 notices, 30 invitations, the owners and admins told of a break-glass counted among them; staging 10 (5), 2 with 2, 6. The two at every count send 80 + 20 = 100 a day, the plan's whole day; a month at that rate would pass the 3,000 |

The steps by hand, in order (the first three were done on 2026-12-12):

1. A Resend account, the owner's.
2. Both sending domains added to that one account, in the Tokyo region, with sending on,
   receiving off and no tracking: `staging.inferno.racing` and `inferno.racing`. Production's is
   there before production mails because the proof's second step asks staging's key to send as
   it: a domain the account has not verified is refused for that reason, which proves nothing
   of the key.
3. For each domain the three records Resend lists, at DNSimple ("The domain" below): the
   signing key, and the MX and SPF records of the `send` name under it. Resend lists a fourth, a
   CNAME that moves the domain's sending onto Resend's own servers ("Forge"); it is left out
   on purpose (it cannot be undone, and the three records send through Amazon's mail service),
   so each domain reads "partially verified". Measured on 2026-12-12: a message from staging's
   sender to Resend's own test address was accepted and delivered, through Amazon's Tokyo
   region.
4. A release that makes the secret's container: with the switch on, or in production ahead of
   its switch by `mail_key` (ruling 85).
5. In Resend, a key with "Sending access", restricted to the environment's domain; then

   ```bash
   infra/bootstrap/mail_key.sh staging|production
   ```

   which asks for the key without showing it, adds it as a new version, disables the versions
   before it and prints nothing of it. In production the key can be stored ahead of the switch:
   nothing reads it until then (no service's account is granted it; the project's Owner can
   read it), and it cannot be proved until then, since the proof job and the grant come with
   the switch. The proof is run there before production mails.
6. The proof, which is TEMPORARY and runs in staging only:

   ```bash
   infra/bootstrap/prove_mail.sh staging ADDRESS
   ```

   The job (`prove-mail`, a command of the sign-in service's program) takes three steps in an
   order in which a wrong key sends nothing, and passes only if all three hold: the key is
   refused a read (a key that could do more than send is said loudly); the key is refused
   production's sender (a key tied to the subdomain is refused its parent domain); one message
   from staging's sender to ADDRESS is accepted. It never prints the address or the key. A key's
   permission and domain can be changed in Resend's dashboard afterwards, so it proves that
   moment.
7. Only then does `make-team` mail (done: from the release after the proof it mails every
   owner's invitation and writes no link to a log). `prove-mail` is still there, marked
   TEMPORARY: whether production's key is proved with it is to be decided at production's
   switch.

Measured on 2026-12-12 with staging's key (sending access, tied to `staging.inferno.racing`),
read from Resend's own log of the requests: a read is refused with 401 and the error name
`restricted_api_key`; a message from production's sender is refused with 403 and a body that
holds words alone, "This API key is not authorized to send emails from inferno.racing", with no
error name. Resend's pages give no name or form for that refusal, so it is the one answer the
sender knows by its words (`ResendMail.KeyNotAuthorizedFor`, compared and never kept or
printed), and the proof's second step holds on exactly it: a key tied to a subdomain is refused
its parent domain.

The proof passed on staging on 2026-12-12, all three steps, and its message was accepted and
delivered through Amazon's Tokyo region, carrying the `Auto-Submitted` header (Resend's log of a
request shows the headers of one it accepted and leaves them out of one it refused).

The proof's message arrived in a Google-hosted inbox, not in spam (the owner's, 2026-12-12):
DKIM passed, signed as `staging.inferno.racing`, the visible sender's own domain; SPF passed on
the bounce address, which is under `send.staging.inferno.racing`; no DMARC verdict was given,
since `inferno.racing` has no DMARC record yet.

Not yet done (#527): the DMARC record; a message to a Japanese mobile carrier's address.
`staging.inferno.racing` is a CNAME to Hosting, so no record of ours can be at that exact name;
SPF is checked on the bounce address, which has its own record, so that did not matter at
Google. Should a carrier ask for an SPF record at the visible sender's own name, the CNAME
would have to be replaced by address records; the apex has no such limit.

**Enrolling by invitation** (#434 B2, B7; #433 rulings 88 and 101). Enrolling signs the person in
to the web app, in three steps:

1. The link `make-team` mails opens the web app's static page `/invited` (`cloud/web/`), with the
   team and the token after the `#`. The page takes the fragment out of the address bar at once,
   starts a sign-in in the tab as "Sign in" does (a PKCE verifier and a state in the web app's
   `sessionStorage`; "The web app's session" below), and replaces itself with the sign-in host's
   `/invitation`, with the invitation, the challenge and the state in that address's fragment.
   The page asks no server anything: the sign-in host it goes to is its own table's, each
   environment's web app and sign-in host as `Service/Deployment.cs` names them (a test holds the
   two equal, the desk's pair included), and on an origin the table does not hold it says so and
   sends the invitation nowhere. The token is never kept, logged or sent to the web app's server.
2. The sign-in host's page `/invitation` (`cloud/signin_web/`) enrols the person: the passkey is
   saved and the account made; or, where the invitation's address has an account, the account's
   own passkey accepts it ("Accepting with an account" below). `accept` answers the account's
   pass, made in its own transaction as `finish` makes one; the page keeps it in its memory alone and goes on by the
   sign-in's own routes, `team` (which checks that the membership is live) and `code`, back to the
   web app's `/signed-in` (below, "Signing in").
3. `/signed-in` finishes it as any sign-in: the web app takes only a code whose state and verifier
   it made itself in that browser.

| | |
|---|---|
| The web app's `/invited` | Hosting serves it with `/app`'s and `/signed-in`'s five headers (its policy keeps `frame-ancestors 'none'`; `no-store`). Of a fragment it takes only a team's id, a dot and a token of 43 characters. It makes no request |
| The sign-in host's `/invitation` | reads the team and the token from the fragment, takes the fragment out of the address bar, and keeps it in the page alone (a reload asks for the link again); the same for the web app's challenge and state, carried on only where the challenge is 32 bytes in base64url and the state is not empty. A fragment of the invitation alone (`<team id>.<token>`, a link that names this page directly) enrols as well. Hosting serves it with a content policy that allows the host's own script, stylesheet and requests and nothing else (no service worker), and with `Cache-Control: no-store`, on every path of the site: a rule of `firebase.json` can also land on what the service answers, which is `no-store` itself, so no other value is safe there |
| `POST /api/invitation/open` | given the team and the token: a ceremony bound to that invitation (five minutes, single use) with the passkey options, and what the page shows (the team's name, the role, the person's name, the address, `guardianConsent` and `hasAccount`). Where no account has the address, a registration's; where one has, an assertion's, whose options name no account and list no passkey, as `begin`'s. An invitation of a team being deleted opens nothing and answers `{"teamDeleting":true}`, which the page shows as "This team cannot be joined now." (#433, ruling 107) |
| `POST /api/invitation/accept` | given the browser's answer to the ceremony, and to a registration's the birth date and the country the person declared ("Who may join" below): in one transaction the ceremony is used, the invitation closed and its address cleared, and, to a registration's, the account (its address the invitation's, verified by the link, with what it declared), its first passkey, the membership (its audit row is the trigger's, naming the account as `user`), the account's security event `enrolled` and the account's pass (five minutes, no team, as `finish` makes one) are written; to an assertion's, what "Accepting with an account" says. Answers the pass and the team. A refusal makes no pass |

- **What the person sees where it does not sign in.** Enrolling stands whatever comes after it:
  - the sign-in host's `team` or `code` refused or not answered after `accept`: the page says the
    passkey is saved, to sign in with it from the app, and links to the web app's origin;
  - a link that reaches the sign-in host without a challenge (one that names the sign-in host's page
    directly, or one the web app sent on without one) or with one that cannot be: the same, after
    enrolling;
  - `/invited` where the browser cannot start a sign-in (no `crypto.subtle`, the site's storage
    refused, a digest that fails): it sends the browser on with the invitation alone, and the
    person enrols and then signs in;
  - `/invited` on an origin its table does not hold (Hosting's own addresses of the site, `www`,
    another port or scheme): it says an invitation cannot be accepted at that address and sends
    nothing anywhere. The web server plays no part, so `/invited` sends a person on to enrol
    where the server has no API (production until its switch) as anywhere else.
- **A browser signed in to the web app already**, as someone else or in another team: `/signed-in`
  sets the new session's cookie and mark in place of the old, and every open tab reloads into the
  new team. The earlier sign-in is not ended at the sign-in service: nothing in the browser holds
  its token any more, and it stays live until it lapses. This is what a second "Sign in" finishing
  in the browser does, so it is no worse than pressing "Sign in" again.
- **Stated cost** (#433 ruling 101): whoever could change the web app's pages could take an
  invitation's token before it is used. Nothing else names where the token goes: the table is
  part of the pages, and `/invited` reads no server's answer.
- **Recovery is unchanged**: it enrols a passkey and does not sign in.

**Accepting with an account** (#434 slice 6; #433, rulings 97, 101 and 104). An invitation to an
address that has an account is accepted with that account's passkey: the account joins another
team only by an invitation to its own address.

- **What the link's holder learns**: the invitation's own fields, which the link shows anyway, and
  that the address has an account (`hasAccount`), which they need to know which passkey to use.
  Nothing else of the account: not its teams, not its passkeys (the options list none), not its
  name. The page asks for that account's passkey. Every answer that does not accept is refused
  alike (`400 {"error":"refused"}`): a passkey the service does not know, one of an account of
  another address, and the passkey of the account whose address changed between the opening and
  the answer. The page then says that the passkey could not accept the invitation, to use the
  passkey of the account at this address, and, if the address has changed since, to ask for a new
  invitation to it; it names no other address, and does not tell the browser to forget the
  passkey (it is another account's, or this account's from another device). A registration
  refused still tells it to forget the one just made. An invitation opened before an account took
  its address (the page saving a passkey for it) is refused at `accept`, nothing made, and asks
  for the account's passkey when opened again.
- **What a refusal writes**: the ceremony used, always, and nothing that names an account until
  the address is matched. A passkey of an account of another address leaves no trace in that
  account: its counter is not moved and no `passkey used` event is written, since the address is
  compared, under the account's hold, before the counter and before any event. The counter is
  moved only once the address matched, the team's lock was taken and no membership of the
  account or the person was found; a refusal after that (the invitation revoked or accepted
  meanwhile) keeps the counter moved and writes no event. `passkey used` and `joined` are
  written only with the membership.
- **In one transaction, under the locks, in this order**: the ceremony used (an assertion's, bound
  to the invitation; a sign-in's `finish` cannot use it, nor `accept` a sign-in's); the
  invitation read again (pending, unexpired, its person not removed, its team active); the answer verified by the passkey library; the account the passkey
  names shared (`for share`), before any row of the team, so that its recovery, the confirmation
  of a change of its address and a removal of it run before or after and never beside; its
  address, read under that hold, the invitation's; its ages, by its stored birth date ("Who may
  join" below); the team's lock, as every step of the members
  page takes it (asked twice where the owner changed meanwhile; an owner's invitation, from
  `make-team`, takes none, its team having no owner yet); no membership of the team, live or
  ended, of the account or of the invitation's person; the passkey's counter moved, which reads
  the passkey again under the hold, since a recovery deletes passkeys; the account named as who
  acts; the invitation closed by the one update that finds it pending; the membership with the invitation's role and person, scoped where it is
  and with the consent it carries (its audit row the trigger's, naming the account as `user`); the account's events `passkey used` and `joined`
  (naming the team, the invitation and the passkey; "Joined a team by an invitation" on the
  account's page); the account's pass. Nothing of its other teams, its sign-ins or its other
  passkeys is touched. A refusal commits what came before it and nothing more (above). A
  membership that is ended counts: its account and person
  are not made members of the team again by an invitation while it is there.
- **Then the page goes on as after enrolling**: `team` and `code` with the pass, back to the web
  app's `/signed-in`, signed in to the new team (ruling 101). Where they fail, the page says the
  person is a member and to sign in from the app. **A tab of `/app` signed in to another team**
  (#564): `/signed-in` replaces the cookie and the mark, and that tab, which keeps the mark it
  loaded with, reloads into the new session before its next request, when it is shown again, or
  when the other tab writes the mark; it is then in the new team. The old sign-in is not ended,
  as above.
- **A member removed and invited back** joins as a new membership (the same person where the
  invitation names them): the sign-ins the removal ended stay ended, and only a new sign-in
  enters.
- **Registrations to one new address from two teams**: the account is made by an insert that
  does nothing where the address was taken meanwhile; the second, finding that after closing its
  invitation, is rolled back whole (its ceremony unused, as where the database refuses), and its
  invitation stays pending, and that invitation, opened again, asks for the passkey the
  first saved.
- **Tested with real concurrency, both orders each** (`AcceptExistingLockTests`): against the
  account's recovery and the confirmation of a change of its address (the account's hold decides);
  against a revocation of the invitation (the team's lock, and the invitation's update); against
  the removal of the member who made the invitation (ruling 104: the team's lock); two acceptances
  into one team, of one account for two people or of two accounts for one person (the team's lock:
  the second is refused, not failed on a unique key); and two registrations to one new address.
  A registration takes no team's lock: one and an acceptance with an account that name one person
  at once meet on the membership's unique key, and the second is rolled back whole and answered
  503; its invitation stays pending, and is refused when tried again.
  Against the deletion of the account (`DeleteAccountLockTests`, both orders): the acceptance
  first is waited for, and its new membership deleted with the account's others; the deletion
  first leaves the acceptance an account that is gone, refused with nothing written, and the
  invitation pending.

**Who may join: the birth date, the country, a guardian's consent and a scope** (#434 B7; #433,
rulings 16, 94, 95, 96 and 103; slice 6). The service holds the rules (`Ages` and `Countries`
in `cloud/Data`); the invitation's page has a copy of the ages and the lists, which a test holds
equal, so that it can say which rule before a passkey is made.

- **A new account declares** its birth date and the country where it lives on the invitation's
  page, before the passkey is made. `accept` takes them with a registration's answer
  (`birthDate`, `yyyy-MM-dd`, and `country`, two upper-case letters; both or neither, and
  never with an assertion's), checks them again right after the invitation is read again, before
  the passkey library is asked, and keeps them on the account in the acceptance's transaction.
  The page says what they are for and who sees them: used only for the three ages and where the
  service is offered, kept with the account, neither shown to the team, and an owner who tries
  to hand the team over learns only whether the member can own it. So it is: only the sign-in
  service's role and the migrator read the two columns (not the web server's nor support's), the
  sign-in service reads the date only as a bool for an age, no answer of any route holds either,
  and nothing is exported or audited of them. No step changes a birth date or a country once
  declared: the sign-in service may insert them and not update them.
- **The rules**: under 13, refused; under 18, by an owner's invitation (`make-team`'s), refused;
  under 16, by an invitation that carries no guardian's consent, refused, and it takes a new
  invitation that does (ruling 95); a country where the service is not offered, or a code ISO
  3166-1 does not assign, refused. A person is of an age on the day of the month they were born,
  that many years on, by the UTC date of the service's clock (the page's too); one born on the
  29th of February is a year older on the 1st of March of a year that has none. Handing a team
  over asks 18 by the same rule and the same statement.
- **Where the service is not offered** (`Countries.NotOffered`, each code with why): the EEA
  (the European Union's 27, Iceland, Liechtenstein, Norway), the United Kingdom and Switzerland.
  A country that is refused is refused with every territory of its own that has a code of its
  own, whatever law applies there and however few live there: Denmark's Faroes and Greenland,
  Finland's Åland, France's outermost regions and overseas collectivities and its southern lands,
  the Netherlands' Caribbean, Norway's Svalbard and Bouvet, the United Kingdom's Crown
  Dependencies and Overseas Territories. Andorra, Monaco, San Marino and the Vatican are states of
  their own outside the EEA, and Antarctica (`AQ`) is nobody's: each is taken as any other code.
- **Not built**: #434 B7 also refuses a team based where the service is not offered. A team has
  no country: `make-team` asks none, and nothing refuses a team for one.
- **A refusal writes the ceremony's use and nothing else**: no birth date or country of someone
  refused is kept, logged or answered. The answer is the one refusal; the log has the rule
  ("under 13", "a country where the service is not offered"), never the date or the code; the page
  has said which rule in plain words before the passkey was made.
- **An account that exists is not asked** (ruling 94): its stored birth date is read for the
  three ages, a bool for each (`AccountWasBornBy`: the date never leaves the database), in the
  acceptance's transaction, under the account's hold, once its address matched. One with no birth
  date is refused. One with no country passes: an account made before countries were asked has
  none, and none is asked of it. The page's refusal names the ages, as it cannot know which one.
- **A guardian's consent** goes from the invitation to the membership, when it was confirmed and,
  as who confirmed it, the person who invited. An owner's invitation carries none.
- **A scoped invitation makes a scoped member** (ruling 96). An admin is never scoped (`0007`, on
  the invitation and on the membership; ruling 103). Until the scope editor (#438), a scoped
  member sees none of the team's data: no route of the web server serves team data yet, and the
  first that does must refuse a scoped member (`guard.enter` answers `scoped`); no policy of the
  team tables holds it. The page that invites says no more than that: a scoped member sees nothing
  of the team's data until someone gives them something to see, which cannot be done yet. On the
  members page a scoped engineer sees what any engineer sees, the invitations they made, and
  every invitation they make is scoped. The scope editor (#438), which first lets someone scope a
  member, must settle the pending invitations with no scope that member made before.
- One account's birth date was entered by hand, once, on staging (ruling 94); no page asks an
  existing account for one.

- **Every route of the API is a write and is checked before its body is read**: exactly one
  `Origin`, equal to the sign-in host's origin from the service's compiled table, and the header
  `X-Inferno: 1`, which a page of another origin cannot send without the browser asking first;
  the service answers no such question (no `Access-Control-*` header exists). The check reads a
  mark on the route that routing matched, so no spelling of a path reaches a handler without it. The service's own
  `run.app` address is refused like any other origin. No route reads a cookie or sets one.
- **A refusal says nothing of why** (`400 {"error":"refused"}`): a link that names no
  invitation, one accepted or expired, one whose person was removed or whose team is not
  active, a registration to an address that has an account by then, a ceremony used, expired or
  another invitation's, an answer the passkey library refuses, a passkey of an account that is
  not the invitation's address's, an account or person a member of the team already, a person the
  invitation may not take ("Who may join" above). Why goes to the service's log, without
  the address, the token, a birth date or a country. A database that cannot be reached is a 503.
- **An answer uses its ceremony whatever comes of it**: the ceremony is marked used by the one
  update that finds it unused, before anything is verified, and a refusal after that is
  committed. Anything the database refuses rolls the whole back.
- **The passkey library is ASP.NET Core Identity's `PasskeyHandler`, called directly** (no
  Identity registration, no Entity Framework, no cookie): the relying-party ID and the one
  origin an answer may come from are the compiled table's, never the request's; user
  verification is required, the passkey must be discoverable, no attestation is asked for. It
  asks the database two things (whether the new account's id exists; whose a passkey id is) on
  the ceremony's own transaction. The library's state is kept in the ceremony's row as the
  library gives it: the challenge, the new account's id, the address and the person's name.
- **No service holds a key ring**: the Data Protection provider of both services refuses
  (`Service/NoKeyRing.cs`), so anything that would sign or encrypt with a key of the
  container's own fails in a test.
- **A used or expired ceremony goes an hour after**, by the job runner's sweep (below), and with
  it the address it holds.
- **At a desk** (`just cloud-run-signin` and `just cloud-run`, then `just cloud-local-make-team
  TEAM OWNER ADDRESS`): the service on `http://localhost:8081` with the throwaway PostgreSQL of the
  tests and the web server on `http://localhost:8080`, each serving its site's pages itself with the
  headers `firebase.json` gives them, which its own answers with `200` are given too, as Hosting
  gives them; the printed link opens the web server's `/invited`. The environment `local`, its
  database by host and port with no password, and the page serving are compiled into a Debug
  build only: the published programs stop at start on `INFERNO_ENVIRONMENT=local` like any name
  they do not know, and the reference check refuses a published assembly that holds a desk-only
  name. At a desk nothing is mailed: `make-team` prints the invitation, link included, in place
  of sending it. If you override the throwaway database port with `INFERNO_TEST_POSTGRES_PORT`,
  set it for all three recipes. Do not run `just cloud-test` in the same checkout while it is up:
  it resets the same database.

**Signing in** (#434 B2; slice 4). The sign-in host's page `/` is opened by the web app with a
PKCE challenge and the app's own state in the fragment; the person signs in with a passkey,
picks a team, and is sent back to the web app with a single-use code. The web app's server
redeems the code for the sign-in's token. Opened without a challenge the page signs nobody in
and links to the app.

| Route | Called by | What it does |
|---|---|---|
| `POST /api/web-app` | the pages | the web app's origin, from the service's compiled table (a static page must not derive it from its own address) |
| `POST /api/sign-in/begin` | the page | an assertion ceremony (five minutes, single use): any discoverable passkey, user verification required, nothing about any account; past the instance's bucket, "busy" (503) before anything is read (below) |
| `POST /api/sign-in/finish` | the page | in one transaction: the ceremony used, the answer verified against the stored passkey, the passkey's counter and last use moved, the account's event `passkey used`, a pass (five minutes, no team); answers the pass and the account's teams with a live membership, and apart from them (`deleting`) the teams of a live membership that are being deleted, each with its name and whether the account is its owner: the page lists them under the teams it can pick, with no button, saying the team is being deleted by its owner, or to its owner, to restore it on the account page |
| `POST /api/sign-in/team` | the page | given the account's pass (`finish`'s, or `accept`'s on the invitation's page) and a team the account has a live membership of: a second pass, for that team, that ends when the first does |
| `POST /api/sign-in/code` | the page | given a team pass and the PKCE challenge (exactly 32 bytes): a code good for 60 seconds, and the address to return to, which is the web app's origin and `/signed-in` from the compiled table, never the request's. The page adds the code and the app's state to that address's fragment; the service never sees the state |
| `POST /server/token` | the web app's server | given the code and the verifier: the code is used by its one update, then the verifier's SHA-256 is compared with the stored challenge in constant time, the membership is checked again, and the sign-in is made (`browser`, 90 days at most) with the event `signed in`; answers the token, once |
| `POST /server/revoke` | the web app's server | ends the sign-in a token names; the same answer whether or not it names one |

- **Two kinds of route, each with its own check on the route routing matched** (a test holds
  every route but the pipeline's two to exactly one): a page's route needs the sign-in host's
  `Origin` and `X-Inferno: 1`; a server's route needs **no `Origin` at all**, which a browser
  cannot leave out of a request to another origin, and what it is given is its own proof (the
  verifier; the token). No service holds a credential for another.
- **A pass, a code and a token are each 256 random bits**, given out once in base64url; the
  database keeps the SHA-256 of the 32 bytes and finds the row by it. A live membership is one
  not ended, of a person not removed, in an active team.
- **The passkey's counter must rise when either the stored or the answered one is not zero**:
  the library holds it and so does the update's own condition. A wrong verifier leaves its code
  used. An answer that fails uses its ceremony.
- **The passkey library hides nothing of ours.** It turns every exception inside a verification
  into a refused answer, a failed database read among them; whatever our own code throws while the
  library runs it (the store's lookups and its refusing members, the origin rule) is kept and
  thrown again once the library has answered, so a database failure is a 503 and a
  rollback, in enrolment as in sign-in, never a refused passkey.
- **The pages share one script** (`common.js`: the requests, WebAuthn's JSON form, and the
  keeper of the ceremony a press uses); a press calls the browser's passkey dialog with nothing
  awaited before it.
- **The limit on anonymous begin** (#646; `cloud/SignIn/Begins.cs`). `begin` is the one route
  where anyone, with no account and no link, has a row written per request. Each instance keeps
  a token bucket of its own for it: 20 at once, refilled at 2 a second, by the service's clock.
  A begin past it is answered "busy" (`503`, `{"error":"busy"}`), before its body is read or
  the database touched: no ceremony, no event, and a log line at most a minute that says how many
  were turned away and nothing of who (no address, agent, cookie or body). The pages say "Too
  many people are signing in right now" for it. The bucket is not the asks' gate (`Asks.AtOnce`):
  neither is taken for the other, so a begin turned away tells nothing of the asks in hand, and
  begin's answer depends on no account to begin with (`BeginLimitTests`).
  - **What it bounds**: the service's two instances at most write begin's ceremonies at 2 x 2 a
    second, 14,400 an hour, and two bursts of 20, 14,440 in the hour between two runs. The sweep
    (#629) runs hourly (`jobs.tf`, at :07) and removes a ceremony an hour after its five minutes,
    up to 20,000 of them a run (`SystemDatabase.MostCeremonies`, above the 5,000 of every other
    kind), more than that hour makes. So under a flood held at the bucket's rate a ceremony lives
    at most five minutes, an hour and the hour to the next run, and they stay under about 30,000;
    `SweepTests` holds the run's most above the buckets' hour from these numbers.
  - **What it costs**: while a flood lasts, every begin on its instance is "busy", a real
    person's among them; begin names nobody, so no one can be counted apart, and an address
    behind Google's front end is not one to trust.
  - **The other routes that begin a ceremony are not anonymous**: every ceremony is begun under
    the bucket (begin's), by a live link's token, or by a pass the step checks before the insert.
    By a link's token: the invitation's (`/api/invitation/open`, a registration or an
    assertion) and recovery's (`/api/recovery/open`); a link that names nothing writes no
    ceremony. By a pass: a passkey added on the account's page (`/api/account/passkeys/begin`),
    which needs the account's own fresh pass; with none, one that names nothing, one expired or
    not fresh, or a team's, it refuses and writes no ceremony. `BeginLimitTests` names each
    statement that writes a ceremony as one of the three kinds, so a new one fails it until it
    is put under the bucket or named as one of the other two.
  - **Built without a ruling**, to be put to the owner: the bucket per instance, and its numbers
    (`Begins.PerSecond`, `Begins.Burst`, in one place). To bound the ceremonies under a held
    flood, the larger cap for the sweep's ceremonies (20,000 a run, its run the longer while a
    flood lasts), of two ways: the other was a begin rate the sweep keeps up with at its 5,000
    (under 5,000 an hour across both instances, about 0.6 a second each). The other way, for later, if staging's
    log shows floods the bucket lets through: a ceiling in the database on live sign-in
    ceremonies, checked by begin before its insert, exact across instances, at a read per begin,
    and shutting sign-in out until the flood's ceremonies expire. Cloud Armor's rate limits need
    a load balancer, which breaks the idle ceiling.
- **Owed**: the fresh assertion (`asserted_at` stays empty).

Sign-in on staging, 2026-12-11 (a throwaway team, its owner enrolled and then signed in, in a
headless Chromium 151 with a virtual authenticator; the web app stood in for by the driver; no
real key yet):

| Asked | Found |
|---|---|
| `/` behind Hosting | the sign-in page, with the site's headers; the fragment gone from the address bar once read |
| The sign-in | ready 0.4 s after the page loaded; one press, the passkey dialog asked for 0.4 ms after it with no request in between; one team, so straight on |
| Where it returned | the web app's `/signed-in` with the code (43 characters) and the state it was given in the fragment; no `Referer` |
| `POST /server/token` through Hosting with no `Origin` | `200`, a token of 43 characters, no `Access-Control-*` header; asked again with the same code, `400`; asked with an `Origin`, `403` |
| `POST /server/revoke` | `200 {}`, and the same asked again |

Enrolment on staging, 2026-12-11 (a throwaway team made by `make-team`, its owner enrolled in a
headless Chromium 151 with a virtual authenticator; no real key yet):

| Asked | Found |
|---|---|
| `/invitation` behind Hosting (`cleanUrls`) | served by Hosting as the page, not passed to the service |
| The headers `firebase.json` gives the sign-in site | on the page, the script and the stylesheet, and also on what the service answers through Hosting (`/health` carries the content policy): a header rule lands on a rewrite's answer, which is why the cache rule is `no-store` |
| An API answer through Hosting | `no-store`; a refusal is `400 {"error":"refused"}`; a path in another letter case with no `Origin` is `403` |
| The enrolment | the page showed the team, the role and the person; one press, the passkey dialog asked for 0.3 ms after it with no request in between; open and accept each `200`; the page said saved; no content-policy violation |
| The link opened again | "already been used or has expired" |
| What the database holds, read by the support reader after an entry | one membership (owner, not scoped, with an account); the invitation accepted, its address cleared; the audit rows `operator` / `team made` and `database role signin_role` / `membership made` |
| The service's warnings in that hour | its own refusals, a browser's `/favicon.ico` (404), and strangers asking for key files and `phpinfo.php` by name (404 each: no such file exists anywhere) |

**One account removed by hand** (#433, ruling 87; 2026-12-12). The owner's own account on
staging was deleted so that its address could be invited again and enrolled through the mailed
invitation: an exception, once, to "an account that owns a team is not deleted" and to "nothing
is changed by hand". No password and no new login or right was made: the owner's Google login
was given, for the length of the work, the right to take a token of the sign-in service's
account, signed in as that service through the proxy, took `signin_role` and in one transaction
deleted the account's one membership and then the account (its passkey, sign-ins, passes, codes
and events went by their keys); the grant was removed after. The team it owned is still in the
registry with its person and no member, until slice 7 can purge it. `make-team` then made the
team again and mailed the owner's invitation: the first invitation mailed for real. It arrived
in the inbox, enrolled a passkey and signed in to the web app (the owner, the same day): the
whole path from `make-team` with nothing done by hand, and the first passkey of a real person
verified by the services as built on .NET 11.

**Recovering an account by email** (#434, "The email address, and recovery"; slice 5). For
someone who has lost every passkey: whoever holds the mailbox holds the account, in every team
it is in, which is a stated limit.

| | |
|---|---|
| The pages | `/recover` asks for the address; `/recovery#<token>` is where the mailed link opens: it takes the token out of the address bar, shows the account's address and saves one new passkey. The sign-in page links to `/recover` |
| `POST /api/recovery/ask` | given an address. One that is not an address is refused at once. Every other that is taken gets the same `200 {}` three seconds after it was read (the floor), whatever happened: no account has it, a link was mailed, the address is at its cap, the environment is at its count, the send failed, the database failed. Work still running at 2.5 seconds is cut; an asker who goes away cuts nothing: the ask is carried to its end, and keeps its place among the instance's 8 and its request until the floor, as every ask does, so that the next ask's answer does not say whether a link was being sent. Nothing is written for an address no account has, and nothing is ever mailed to one. An instance takes 8 asks at once: one more is answered at once, before its body is read, with `503 {"error":"busy"}` |
| `POST /api/recovery/open` | given the link's token, while the link is unused, not ended and not past its 30 minutes: a registration ceremony bound to that recovery (five minutes, single use), with the passkey options and the account's address |
| `POST /api/recovery/finish` | given the browser's answer: in one transaction the ceremony is spent, the recovery used, the account's other recoveries ended, every earlier passkey deleted and the new one saved, the account's passes deleted, its unused codes spent and every sign-in ended, the account's security event written, and each team the account is a live member of given one audit entry (`account recovered`, `by email`, with nothing of the account's other teams). It does not sign in |

- **Nothing made before a recovery admits anyone after it**: a passkey, a session, a pass, a code
  or an earlier link. A step that turns one of those into another (picking a team, making a
  code, redeeming one) takes the account's row before anything else of the account and reads
  what it stands on again, so that it either finishes before the recovery, which then ends what
  it made, or is refused after it. Every transaction that locks the account's row locks it
  first.
- **Limits** (`cloud/SignIn/Recovery.cs`, the environment's in `MailDay.cs`): 3 links for an
  address in any 24 hours, so that the form cannot flood a mailbox; and for the environment in a
  UTC day 20 (5 in staging), past which only an address's first link of its 24 hours is still
  mailed, up to 40 (10), so that the form cannot spend the mail plan's 100 a day. At a
  limit nothing is written or mailed and the answer is the same; the environment's counts can
  be passed by the few asks that run at once. Stated costs: someone who knows an address can
  spend its three links (each still goes to the mailbox alone, and the account can ask again
  when the first is a day old), and someone who knows forty accounts' addresses can spend the
  environment's day (seven would do it with one count, which is why there are two). One more,
  found by the review and left: the environment's count moves only for an address that has an
  account, so someone with about seven accounts of their own can bring the day to one short of
  20, ask for another person's address and then for a second link of their own, which is mailed
  only if that address has no account: one address a day, and only by someone already invited.
- **A flood of asks** cannot fill the service by the floor: each instance holds 8 at once (16
  of the two instances' 160 requests) and turns the rest away unread. Anonymous sign-in starts
  have a bucket of their own (`begin`, above), apart from this gate.
- **The floor is to be tuned** from the service's own log, which says how long each send took
  (in milliseconds, with no address); a revision's first send also reads the mail key. Not yet
  measured on Cloud Run: whether an ask whose asker went away still has the CPU until its floor
  (the service has CPU only while a request is open). If not, its place stays taken past the
  floor, whatever its address, until a later request brings the CPU back, and that request may
  be turned away busy; a send still in flight then ends or is cut by the budget.
- **The service does not start** where it was told its environment and its database and no mail
  key: turning production's switch on needs production's key stored first. A plan of the sign-in
  service without the key's slot, or without being told that slot, is refused (a precondition in
  `sign_in.tf`), and production's tests hold its `main.tf` to keeping the slot ahead of the switch.
- The mail is plain text with no name in it: what it is, the link, 30 minutes, that opening it
  removes every passkey and ends every sign-in, and that it can be ignored.
- Not built: a notice mailed after a recovery (the next sign-in shows it, as ruled); linked
  analyzers, which end with a recovery when #439 makes them. A recovery used, ended or expired is
  removed by the job runner's sweep 48 hours after it was made, once no count reads it (below).

**The account's page, and a change of address** (#434, "The email address, and recovery"; slice 5).
`/account` on the sign-in host asks for one key touch (the sign-in ceremony, which gives an
account's pass and names no team) and shows the account's address, its passkeys and its last 50
security events, as text; a detail holds ids only (a sign-in's names its team by id). Below
them, a new address can be asked for.

| | |
|---|---|
| `POST /api/account/read` | given the pass: the address, the passkeys and the events |
| `POST /api/account/address/ask` | given the pass and an address. Refused at once: what is not an address, and a pass that is not a live account's pass (which tells the asker of their own pass alone). Every other ask gets the same `200 {}` at the floor, by the machinery of a recovery's ask (`cloud/SignIn/Asks.cs`: the floor, the budget, the count of asks in hand, which the two kinds share): the address free, another account's, the asker's own, one with a pending invitation, a cap met, the send or the database failed. Every ask within the caps writes a row and ends the account's earlier ones; only a free address's row holds the address, and only it is mailed a link |
| `/address#<token>` | where the mailed link opens. Opening it sends nothing and changes nothing. One press: the sign-in ceremony again, for a new pass, then the confirmation |
| `POST /api/account/address/confirm` | given a pass and the link's token: in one transaction the account's row is taken, the change must be this account's, unused, not ended, not expired, **the pass made after the change was asked for** (by the database's own times; the pass the ask was made with, or any older one, gets the usual refusal and leaves the change to be confirmed), and its address still free (no account's and no pending invitation's); the account gets the address, verified now; the change is used and the account's others ended; **every open recovery of the account is ended** (their links are in the old mailbox); the account's event is written, holding neither address, and **each team the account is a live member of is given one audit entry** (`address changed`, by the account as `user`, naming its membership there, with the old address and the new: #433, ruling 100, under which an address stays in those logs for their 180 days, after its account is deleted too); and **the notice is mailed to the old address before the commit** (5 seconds at most): a notice that cannot be sent rolls the change back and answers 503, so no change commits unannounced. Once the notice is begun, an asker who goes away cuts neither its send nor the commit, so that an old address told of a change has it made; before, the asker's going away rolls the whole back. An address taken by another transaction at that instant fails on the unique key; a second short transaction, which the asker's going away does not cut, then ends the change and the answer is the usual refusal (cut at 5 seconds, it answers 503 and leaves the change pending) |
| `POST /api/account/delete` | given a pass, the address the page showed and the word typed on the page (`delete`): the account deleted, all of it or nothing, in one transaction (below). The pass must be the account's own, unexpired, and **made by its passkey within the last two minutes** by the database's clock (a pass lasts five minutes from its passkey, and a team's pass ends with its account's, so the check reads the time left, which holds for both kinds): the page asks for the passkey again and sends the pass that touch gave. The address must be the account's as it is now, read under its hold, so that another account's passkey, offered on a shared device, deletes nothing. Answers `{"deleted":true,"ownsTeam":false}`; an account that is the owner of a team gets `{"deleted":false,"ownsTeam":true}` and nothing changes. Everything else is the one refusal (`400`, the reason in the log): another word, an older pass, a team's pass, an expired one, an address that is not the account's (the log names none), a malformed body, an account already gone |
| `POST /api/account/teams-deleting` | given the pass: the teams the account owns that are being deleted, each with its id, name, status, when it was marked and when its 14 days end |
| `POST /api/account/restore-team` | given a pass made by the passkey within the last two minutes and a team: the team restored, by its owner alone, while its 14 days run ("A team being deleted" below). Answers `{"done":true}`; everything else is the one refusal, the reason in the log |
| `POST /api/account/purge-team-now` | given such a pass, a team and its name as typed on the page, which must be the registry's: the team's 14 days brought to an end now, by its owner alone, so that the job runner's next run purges it. Answers `{"done":true}`; everything else is the one refusal |

- **Confirming needs the passkey again, not the link alone**: a mistyped new address mails the
  link to a stranger, and whoever holds an account's address can recover the account. The pass
  of the ask does not confirm it, so one five-minute pass and a mailbox of one's own cannot move
  the address. This is stricter than the plan's wording and is to be confirmed by the owner.
- **Recovery, both ways**: a completed recovery ends the account's pending changes (a link made
  before it must not move the address after it), and a confirmation ends the open recoveries.
  Tested in both orders with real concurrency, as are an ask against a confirmation, two
  accounts confirming one address, and a sign-in during a confirmation (it waits; no deadlock).
- **Limits** (`cloud/SignIn/AddressChange.cs`, the environment's in `MailDay.cs`): 30 minutes a
  link; 3 asks an account in 24 hours; 5 an environment in a UTC day (2 in staging), each with
  its notice.
- **Stated costs**: where the database is unreachable as the pass is checked the ask answers
  503 at once and not at the floor, which says nothing of the address; while a confirmation
  sends its notice, the account's own sign-ins wait for it.
- The two mails are plain text with no name: to the new address what it is, the link, 30
  minutes, that it needs the account's passkey and can be ignored; to the old address that the
  account was given another address (which is not named), when, that signing in is unchanged,
  and to tell the team's owner if it was not asked for (no mailbox of ours exists to write to).
- **Deleting the account** (#434 B8; #443 K8; #433, ruling 104). Under the account's page, an
  outlined button opens a question in the page that says what goes and what stays; the red
  button shows once `delete` is typed, and its press asks for the passkey again. The page reads
  the account with the fresh pass and sends the deletion only when it is the account shown (a
  passkey of another account deletes nothing). In one transaction
  (`cloud/Data/SignInDatabase.DeleteAccount.cs`): the account held (`for no key update`, as a
  recovery holds it), then its passkeys (`for update`); its memberships of every team read, and
  where one is a team's owner, nothing is written; the memberships deleted, each team's audit row
  the trigger's, naming the account as `user`; in each of those teams the pending invitations
  its person there made revoked, each with the team's audit row by the account; then its
  sign-ins' last uses (`sign_in_use`, which has no key to cascade by); then the account, and by
  cascade its passkeys, sign-ins, passes, codes, events, recoveries (with their
  ceremonies) and changes of address. The two statements that cross teams are in
  `SignInAcrossTeamsSql.cs`, with their reasons. No mail is sent.
- **What stays**: each team's person rows and their names (#434 B8), the team's data, its audit
  rows (with an address, under ruling 100, for their 180 days, when the job runner deletes them), invitations to the account's
  address and invitations its person made that were not pending (the job runner clears their
  address 25 hours after each was made). Those to the account's address
  or naming its person stay because invitations by mail make none for a live member or their
  person, and another team's invitation to the address is that team's. **Owed to slice 7**, which have
  no key to the account: a passkey ceremony whose state holds the address, and the ledger's
  entry.

**A team being deleted** (#433, rulings 107 to 109; #434 B8; #443 K8; `0010`). The owner of a
team deletes it and restores it; the operator may delete a team with no owner, with the same 14
days; support may look at it, read-only and recorded, during them. A team is deleted by a mark on
its registry row (`status` `deleted`, `deleted_at`, `purge_after` 14 days on, `deleted_by`, the
owner's account): the guard admits no member to it from then on, the owner included, and a
support membership alone while the 14 days run (below). Its rows stay until the purge.

- **The moves of a mark** are held by a trigger on `operator.team`
  (`operator.team_status_moves`, in the policy script): a mark is whole or absent, a team is
  made unmarked, and a move into, within or out of a mark is one of three, by the sign-in
  service's role and no other (the superuser's and the migrator's included): `active` to
  `deleted` (now, purged 14 days on, counted in UTC as the statements count them, so that a
  session whose zone changes its clocks within them agrees); `deleted` to `active` while the 14 days run (the restore,
  the mark emptied); `deleted` kept while they run with `purge_after` brought to now (purge now).
  The sign-in service's role writes the row by these alone (its `update` is on the four columns);
  a status that is not a mark (a team suspended by hand) moves as before. The job runner's role
  makes one move and no other change of the row: `deleted` to `purging` once the 14 days are
  over (the purge's claim, "The job runner" above).
- **The members page** offers the owner alone "Delete this team…" under the team, with what it
  does: nobody can open the team from then on, the owner included; it can be restored on the
  account's page for 14 days, as it was; then it is purged with everything in it. The press opens
  a question in the page that says so again, adds that nobody is told by mail, and asks for the
  team's name: the red button shows once the name is typed as it is. Its press asks for the
  passkey again, makes the team's pass afresh from it, and sends the mark with that pass and the
  name typed (`POST /api/members/delete-team`). Done, the team is taken off the page, which says
  it is being deleted and links to the account's page. The page's list of teams, as the sign-in
  page's, shows the account's teams being deleted apart, under those it can open: "you are
  deleting it" with the link for the owner, "being deleted by its owner" for anyone else.
- **The mark** (`cloud/Data/SignInDatabase.MarkTeam.cs`), one transaction, in this order: plain
  reads first, which refuse before anything is held (the pass, a team's and unexpired; the
  account's live membership of that team, which must be the owner's, of an active team; the pass
  made by its passkey within the last two minutes), so that nobody else holds the registry row
  against the team's acceptances; the account shared and the pass read again; the team's registry
  row held (`for update`), which must be `active`; the team's lock (asked again where the owner
  changed while it waited); the account's live membership, shared, which must still be the
  owner's (a hand-over that ran meanwhile made it an admin's); the name typed, which must be the
  registry's; then the move (the trigger's first, by the owner's account; the 14 days counted in
  UTC, as the trigger counts them, so in a session of any time zone), with the owner's person
  named as the transaction's actor, as every step of the members page names who acts, so that
  the registry's trigger writes the team's audit row (`team marked for deletion`, below) by that
  person; and the owner's account's event (`team deleted`). The team is the pass's, never the
  request's. The statement takes no account for the operator's mark of a team with no owner
  (ruling 108), which shares it.
  Nothing else is written: the team's sign-ins, passes, codes and pending invitations stay as
  they are, and each way in reads the team's status and admits nobody to a marked team (the
  guard; the members page's steps, whose actor is read in an active team; a code's redemption,
  which reads a live membership of an active team; an acceptance; the team chooser), so a
  restore gives the team back as it was. A step of the members page under way when the mark
  comes is waited for; one that waits for the mark is refused. A hand-over moves the team's
  lock: a mark that waited for it asks again and finds its account an admin, and is refused.
- **Built without a ruling** (rulings 20 and 107 say who and how long, and nothing of these; the
  safer was chosen, to confirm or change):
  - The team's name is typed to mark it, as it is to purge it now, and the service holds the
    name typed to the registry's: a wrong team marked shuts every member out at once.
  - A team's pass made by the passkey within the last two minutes, as a hand-over takes: a
    sitting's five-minute pass marks nothing.
  - Nobody is mailed: no ruling asks for it (ruling 110 is the break-glass's), and the day's mail
    has no room left (#434). Only the owner's account has an event; the members learn of it on
    the sign-in page, which lists the team as being deleted. The web app, whose session the
    guard then refuses, shows its usual signed-out page and cannot say why: its server cannot
    read the registry.
  - Nothing of the team is ended at the mark (sign-ins, passes, codes, invitations): every way
    in refuses a marked team, a support membership's sign-in is the way in ruling 109 keeps,
    and a restore is to give the team back as it was. An invitation keeps its own 7 days, so
    a restore within them leaves it to be taken up.
- **The account's page** lists the teams the account owns that are being deleted ("Teams you
  are deleting"): when each was deleted and until when it can be restored, with two buttons.
  "Restore the team" and "Purge it now" (which shows its button once the team's name is typed
  as it is) each ask for the passkey again, read the account with the fresh pass and send the
  step only when it is the account shown, as deleting the account does.
- **The restore and purge now** (`cloud/Data/SignInDatabase.TeamDeletion.cs`), one transaction
  each, in this order: the pass read, the account shared, the pass read again (the account's
  own, made by its passkey within the last two minutes); the team's registry row held
  (`for update`), which must be `deleted` with its 14 days running; the team's lock (the owner's
  membership, as every members step takes it, asked again where the owner changed while it
  waited); the account's own owner membership of the team (`for share`): an admin or anyone else
  is refused; for purge now, the name typed; then the move, with the account named as the
  transaction's actor, and the account's event. The team's audit row is the registry's trigger's
  (below).
  Every step that takes the registry row and the team's lock takes the row first, so none waits
  on another in a cycle; the members page's steps take the team's lock and never the row.
- **Every move of a mark is in the team's audit log**: a trigger on `operator.team`
  (`operator.team_mark_audit`, in the policy script, after the row is written) writes the team's
  audit row for the mark (`team marked for deletion`), the restore (`team restored`) and purge
  now (`team to be purged now`), and the purge's claim (`team taken for the purge`, by the job
  runner's role), whatever statement made it, a bare update included, as
  `team.membership_audit` does for a membership. It names the actor the sign-in service set for
  the transaction (the owner's account, as `user`, for the restore and purge now; the owner's
  person, as `person`, for the mark on the members page; the operator, as `operator` with no id,
  for the operator's mark and restore), or else the role that wrote; its
  detail is the status before and after and the mark. A change that moves no mark (a status set by hand) writes
  nothing there. The steps write no audit row of their own.
- **An acceptance of an invitation** shares the registry row (`for share`) before the
  invitation and the team's lock, and accepts only into an `active` team: any change of the
  row, a mark or a plain change of its status by hand, waits for an acceptance under way, or the
  acceptance waits for the change and reads the status it left. No step waits in a cycle: every
  step that takes the row takes it before the team's lock (the mark, the restore, purge now, an
  acceptance), the job runner's claim takes the row alone, and nothing that holds the team's
  lock changes the row.
- **The operator's mark of a team with no owner** (ruling 108; `cloud/Data/SignInDatabase.OperatorMark.cs`,
  `cloud/SignIn/DeleteTeamCommand.cs`): `delete-team mark TEAM NAME` and `delete-team restore TEAM`, a
  command of the sign-in service's code, a job of the set in `modules/platform/sign_in.tf` run under
  its login as make-team is, since the trigger lets that role alone move a mark, and told the
  operator's log's bucket as break-glass is. The owner starts it under their Google login with
  `infra/bootstrap/delete_team.sh staging mark TEAM "NAME"` or `... staging restore TEAM`, which
  refuses production, as the other commands' scripts do. A team has no owner while no membership of it has the role `owner`;
  one whose owner's person is removed still has one. The mark, in one transaction: the registry
  row held, which must be `active`; the team's lock, which must find no owner; no membership of
  the team at all; the name given, which must be the registry's as it is; the mark, by no account
  (`deleted_by` empty), with the operator named as the transaction's actor, so that the registry's
  trigger writes the team's audit row as `operator` with no id; then the entry in the operator's
  log (`team-delete/TEAM-mark-ATTEMPT.json`, ids and times only), before the commit: an entry not
  written rolls the mark back. The restore takes the same holds and moves a team that is `deleted`
  with its 14 days running, marked by nobody, and that still has no owner; its
  entry is `team-delete/TEAM-restore-ATTEMPT.json`. A team its owner marked is its owner's to
  restore. An acceptance of the team's owner's invitation, the one way a team with no owner
  gains one, shares the registry row first: one under way is waited for and the mark then finds
  the owner; one after the mark finds the team marked and is refused. Nobody is mailed: a team
  has members only while it has one owner (`team.membership_one_owner`), so a team with none has
  nobody in it to tell; the run's last line says so.
- **Built without a ruling** (the operator's mark): a team whose owner's membership remains with
  its person removed has an owner, and is refused; nobody is mailed at the mark or the restore,
  there being no member, and the owner's pending invitation is left as it is (it cannot be
  accepted while the team is marked); the operator restores only a team the operator marked
  (`deleted_by` empty), within its 14 days and with no owner, and has no purge now; the mark
  refuses a team with any membership at all, which the trigger already makes impossible, so that
  nobody in the team goes untold, and the restore does not look, since a restore refused would
  leave the team to its purge.
- **Deleting an owner's account** is refused while it owns a team, marked or not: the page says,
  for a team being deleted, to purge it now and come back after the purge, or to restore it and
  hand it over.
- **Support during the 14 days** (ruling 109): the guard's status rule (`guard.resolve`) names
  the statuses it admits: `active` to every live membership, and `deleted` while `purge_after`
  is ahead to a live support membership alone (a viewer's, made with its reason and recorded as
  every membership is); every other status (`suspended`, `purging`, a team whose purge was
  brought to now) admits nobody. `guard.enter` makes the transaction of a request to a team that
  is not `active` read-only before anything is done in it, so such a request reads and never
  writes, the sign-in's last use included. The team chooser and the pick still take an
  `active` team alone, so the way in is a sign-in made before the mark. And
  `guard.support_enter` admits a team in any state, so the support reader enters a team being
  deleted as any other, the entry and the team's audit row written first; the reader has no
  write anywhere. It admits too a team whose purge was brought
  to now, until the purge takes it: the 14 days are a floor for the reader, not a limit.
- Tested on a real PostgreSQL 18: every move of the trigger by each role; the restore and purge
  now with every row of every table before and after; every refusal, changing nothing; with
  real concurrency in both orders, the restore against purge now, against the account's deletion
  and against its recovery, and a mark against an acceptance; and an instance of the release
  before, with its rows, taking `0010` in one deploy that changes none of them. The mark
  (`TeamMarkTests`, `TeamMarkLockTests`): through its route with every row of every table before
  and after, the team's ways in made before it refused while it is marked and working again once
  it is restored; every refusal, alike, changing nothing; and with real concurrency in both
  orders, against a second mark, an acceptance, a step of the members page, a hand-over and the
  owner's account deleted. The operator's mark and restore (`OperatorMarkTests`,
  `OperatorMarkLockTests`): every row of every table before and after, every refusal changing
  nothing and writing no entry, and, in both orders, the mark against the owner's invitation
  accepted (by a new account and by one that exists), against the owner's mark, and against
  itself, and the restore against itself.
- **The purge** and the ledger's entry for a purged team are the job runner's (above).
- **Proved over every table**: `DeleteAccountApiTests` reads every row of every table before and
  after and holds the difference to exactly the rows above, beside a second account that is a
  member of the same teams and whose every row is unchanged; the owner's refusal and every other
  refusal change no row of any table.
- **Races, both orders, with real concurrency** (`DeleteAccountLockTests`): the account's
  recovery, a confirmation of its address, an owner's removal of the account's membership and
  change of its role, an invitation accepted with the account, an invitation the account makes by
  mail (made first, the deletion revokes it; the deletion first, nothing is made and nothing
  mailed), a sign-in under way, an owner's revocation of an invitation the account's person made,
  and that invitation's acceptance. A sign-in moves its passkey's counter before it
  writes the rows that share the account's key, so the account is held against its steps first
  and whole only as it is deleted: held whole first, a sign-in under way and the deletion wait on
  each other. No team's lock is taken: every step that writes a membership of an existing
  account, or an invitation made by one, holds or shares the account first, and a revocation or
  a removal by another member needs nothing the deletion holds. A team's hand-over holds the
  member's account and shares the owner's before anything else, so it runs in a line with the
  deletion of either (below).
- **Several passkeys** (#434 B2). "Your passkeys" lists each by its name ("Unnamed passkey"
  where none), when it was added and when it was last used; "10 of 10" shows only at ten, and
  adding is not offered then. Adding asks for an optional name, then the account's passkey once
  more, then the browser's own window; no link is mailed and no code is made. The page says how
  to add one elsewhere: for a phone, choose the phone in that window and scan the code; for
  another computer, sign in there with the phone first and add one there. The passkey is asked
  for again just before the ceremony opens, so that its pass has nearly its five minutes for the
  browser's window; where anything fails after the browser made the new passkey, the page says it
  was not added, that the one just saved on that device does not sign in and can be deleted
  there, and to try again. Renaming takes the
  name alone. Removing asks once more, naming the passkey, and says that it signs the account
  out on every device; the last passkey is not offered for removal, and the page says to add
  another first (`cloud/Data/SignInDatabase.Passkeys.cs`).

  | | |
  |---|---|
  | `POST /api/account/passkeys/begin` | given a pass its passkey made within the last two minutes, the address the page showed and the name typed (or none): in one transaction the account held (`for no key update`) and the pass read again under it, the address the account's as it is now, fewer than ten passkeys; then a ceremony of its own kind (`new passkey`) bound to the account, five minutes, single use, whose options exclude the account's passkeys |
  | `POST /api/account/passkeys/finish` | given the pass (live), the ceremony, the browser's answer and the name: the account held, fewer than ten passkeys counted under the hold, the ceremony spent by the one update that finds it of this kind, this account's, unused and unexpired; the answer verified by the passkey library and its user handle the account's; the passkey saved in the lowest free place with its name, and the account's event `passkey added` naming the passkey's id. Answers the passkeys. Nothing else is ended. A credential's id saved already, by another step since the library looked, is refused (the insert stands aside on the id's key), the ceremony spent |
  | `POST /api/account/passkeys/rename` | given a live pass of the account (shared, as the page's read shares it), a passkey of the account and the name: the name, and nothing else; no event |
  | `POST /api/account/passkeys/remove` | given a pass its passkey made within the last two minutes and a passkey of the account: the account held, then its passkeys (`for update`), counted under that hold. The last is not removed: `{"removed":false,"last":true,…}`, and nothing changes. Otherwise the passkey deleted and, as a recovery ends them, every pass of the account deleted (the page's own among them), every code not yet redeemed used and every sign-in revoked, since no sign-in says which passkey made it; the account's event `passkey removed` naming the passkey's id. Answers `{"removed":true,"last":false,…}` with the passkeys that remain and the account's newest events, which the page has no pass left to read |

  - **The name** is trimmed and held to 1 to 60 characters with no control (Cc) or format (Cf)
    character, such as a zero-width space, a mark that turns text round or a tag, by the page
    (`/[\p{Cc}\p{Cf}]/u`), the service (`Rune.IsControl`, `UnicodeCategory.Format`) and the
    table's check, which names the code points by range, each end made by `chr()` so that the
    migration writes no backslash (Unicode 17's: U+0001–001F, U+007F–009F,
    U+00AD, U+0600–0605, U+061C, U+06DD, U+070F, U+0890–0891, U+08E2, U+180E, U+200B–200F,
    U+202A–202E, U+2060–2064, U+2066–206F, U+FEFF, U+FFF9–FFFB, U+110BD, U+110CD, U+13430–1343F,
    U+1BCA0–1BCA3, U+1D173–1D17A, U+E0001, U+E0020–E007F); a test holds the service and the check
    to the same set over every code point, so a .NET whose Unicode adds format characters fails
    it until a migration adds them to the check. The page puts the name in as text. It is in no line of the log,
    no event and no audit row.
  - **A ceremony is spent by its own route alone**: every spend names its kind and its binding,
    so a ceremony to add a passkey is refused at a sign-in, a recovery and an invitation's
    acceptance, and theirs at this finish, with nothing written. A refusal before the ceremony is
    spent writes nothing; an answer the library refuses spends the ceremony and nothing else.
  - **Proved over every table** (`PasskeyApiTests`): what an add, a name and a removal change,
    and every refusal changing no row. An added passkey signs in; a removed one does not, and a
    session made before the removal is refused by the guard at the web server's next request.
  - **Races, both orders, with real concurrency** (`PasskeyLockTests`): an add against a
    recovery and against the account's deletion, two adds at nine (one is the tenth, the other is
    refused), two removals at two (one remains), a removal against a sign-in with that passkey
    under way (its pass ends with the rest; the removal first, its counter update finds no row and
    no pass is made), a removal against a sign-in with the passkey kept under way (the removal
    waits for that passkey, then ends the sign-in's pass with the rest; the removal first, the
    sign-in waits and makes its pass after it), an add against its credential's id saved by
    another step (refused, not failed), a removal against a code redeemed meanwhile (codes are ended before
    sign-ins, as a recovery ends them: the code is used, or its sign-in is ended), and a removal
    against a recovery. The account is held
    first, then its passkeys, as a recovery and a deletion hold them.
- A change used, ended or expired is removed by the job runner's sweep 48 hours after it was
  asked for, and its address with it (below). Not built: the web app's link to this page; the
  account's sign-ins on it (slice 8). Not yet run on staging by a person.

**The members page** (#434 B1, B4, B9; #433, rulings 89, 93, 98, 101 and 102; slice 6). `/members`
on the sign-in host asks for one key touch (the sign-in ceremony, as `/account`), then for a team
among the account's teams where its role is owner, admin or engineer (straight on where there is
one), takes that team's pass from `/api/sign-in/team`, and reads the team with it. It changes
four things: someone, invited by mail; a member's role, changed; a member, removed; and a pending
invitation, revoked (below).
The web app's `/app` offers "Members" to those three roles: it asks the web server for the
sign-in host's origin and sends the browser to `/members#team=<the team's id>`. The id is a hint
of which team to offer first and picks nothing; no token, pass or code is in the address.

| | |
|---|---|
| `POST /api/members/read` | given a team's pass: the pass's account's row shared and the pass read again (as `/account` does), then the account's live membership of the pass's team read again with its role, since a pass carries no role and `team` checks only that the membership is live. An owner or an admin is answered the role, every live member, every pending invitation, the team's people who may be invited again (not removed, with no membership, live or ended, and no pending invitation) and the support list's people whose accounts exist, by id and name ("Support let in by a team" below); an engineer, the role and the pending invitations they made, and no member at all (ruling 93). Everyone else is refused alike (`400 {"error":"refused"}`, the reason in the log): a driver, a viewer, a support membership, an account's pass, an expired pass, the pass of a team where the account is none of the three (whatever it is in another), a member removed or ended after the pass was given, a team no longer active |
| `POST /api/members/audit` | given a team's pass and the id of the last entry of the page before (`null` for the first): a page of the team's audit log, newest first, to an owner or an admin (built without a ruling; "The team's audit log" below). Answers `{"entries":[…],"more":…}`: at most 50 entries, each with its id, when it was written, who acted by kind (`actorKind`) and, where that is a person of the team, by the person's name (`actorName`), the action, the person of the membership or invitation it names (`target`) and its detail in parts (`details`: each a `kind` with its `text`, the `name` of the team's person it names, or its time `at`; never an id); `more` says there are older ones, asked for with the last entry's id. Everyone else is refused alike, as by the read (`400 {"error":"refused"}`, the reason in the log) |
| `POST /api/members/invite` | given a team's pass, a role, an address, and a new person's name or one of the team's people (the other null): the invitation made and mailed, by the owner or an admin to be an admin, an engineer, a driver or a viewer, by an engineer to be a driver or a viewer (rulings 93 and 102); `200 {"invited":true}`. Not made now, with nothing written or mailed, `429 {"error":"not-now"}`, one answer that says nothing of why or of another team (the reason in the log, without the address): a count reached, the address an account's with a membership of the team, an earlier invitation to it the actor may not revoke, a person who may not be invited. A mail that cannot be sent, or not within 5 seconds, leaves nothing and answers `503`. Refused alike (`400`): any other reader, a role that is not one of the four or that the actor's does not invite, a name that cannot be one, an address that is not plain, a request with both a name and a person or neither, and one that asks for more (an invitation scoped, or with a guardian's consent, or naming who invited) |
| `POST /api/members/invitation/revoke` | given a team's pass and a pending invitation's id: the members step's locks (below), the invitation read again under them, then one update that finds it pending sets its `revoked_at`, and the team's audit row is written in the same transaction (`invitation revoked`, by the acting member's person, naming the invitation and its role, and not its address). Answers `{"revoked":true}`. Refused alike, nothing written: anyone the read refuses, an invitation of another team, one accepted, revoked, expired or that does not exist, and one the actor may not revoke |
| `POST /api/members/remove` | given a team's pass and a membership of its team: the membership removed, with every way in its account had to the team (below); `200 {"removed":true}`. Refused alike (`400`, the reason in the log): the owner's membership, the actor's own, an admin's or any by an admin but an engineer's, a driver's or a viewer's (ruling 91), any by an engineer, a driver or a viewer, a membership of another team or of none, a pass that is not a team's and unexpired, and an actor no longer a live member |
| `POST /api/members/role` | given a team's pass, a membership of the pass's team and a role (admin, engineer, driver or viewer): the membership given that role, by the owner on any member but themself and a support membership, and by an admin on an engineer, a driver or a viewer alone (ruling 91), who may make one of them an admin and cannot take it back. A member made an admin is no longer scoped (ruling 103), and the pending invitations the member made that the new role could not make are revoked (ruling 104). Answers `{"changed":true}`. Everything else is the one refusal (`400 {"error":"refused"}`, the reason in the log): any other reader, the owner's membership, the role the membership has, a member whose person is removed, whose membership has ended or whose account is gone, another team's membership, a pass that is not a live team pass |
| `POST /api/members/support/grant` | given a team's pass, a person on the support list (the list's id), a reason and the hours (1 to 72): that person let in as a viewer until then, by the owner or an admin ("Support let in by a team" below); `200 {"granted":true}`. Everything else is the one refusal (`400 {"error":"refused"}`, the reason in the log and never the team's words): any other reader, a reason not 10 to 500 characters (counted as the table counts them, not in UTF-16 units) or with a control or a format character (a bidi override, a zero-width mark), hours that are not a whole number from 1 to 72, nobody on the list with the id, an account gone, an account with any membership of the team but an ended support one, a pass that is not a live team pass |
| `POST /api/members/delete-team` | given a team's pass that the owner's passkey made within the last two minutes and the team's name as typed: the pass's team marked for deletion ("A team being deleted" below), by its owner alone (ruling 107). Answers `{"deleted":true}`. Everything else is the one refusal (`400 {"error":"refused"}`, the reason in the log): any reader but the owner, a support membership, an account's pass, a pass that is not a live team pass or was made more than two minutes ago, a team that is not active (marked already, suspended), a name that is not the registry's as it is, and a body that names a team |
| `POST /api/members/hand-over` | given a team's pass that the owner's passkey made within the last two minutes and a membership of the pass's team: the team handed over to that member, who owns it at once, and the owner made an admin (ruling 92). Answers `{"handedOver":true,"cannotOwnYet":false}`; for a member who is not 18 by the account's stored birth date, or whose account holds none (ruling 94), `{"handedOver":false,"cannotOwnYet":true}` and nothing changed, never saying why. Everything else is the one refusal (`400 {"error":"refused"}`, the reason in the log): any reader but the owner, the owner's own membership, a support membership, a member whose person is removed, whose membership has ended or whose account is gone, another team's membership, a pass that is not a live team pass, and one made more than two minutes ago |

- **A member** is shown by the person's name, the role, whether scoped, the account's address
  (none where the account is gone), a support membership's reason, its name on the support list
  (`supportName`) and whether the operator let it in (`byOperator`), the end where there is one,
  the last activity in this team (the latest last use of the account's sign-ins to this team; one
  to another team does not count) and the account's last recovery (its `recovered` event).
  Live members only: not ended, the person not removed. **A pending invitation** is one not
  accepted, not revoked, unexpired and holding its address; it is shown by its address, role, its
  two marks (scoped, a guardian's consent: whether, never when or by whom, so that whoever replaces
  or revokes it sees what it carried), the person it names and who invited (by name; none where the
  id names nobody or there is none), when it expires, and whether the reader may revoke it
  (`mayRevoke`, which the service works out; the page shows the button only there). No statement of
  the page reads a birth date or a country, and of a guardian's consent only whether an invitation
  carries one.
- **Every statement binds its team** (`SignInSql`, "The members page"); none crosses teams. The
  page puts every text in as text.
- **The team's audit log** (#434 B9). **Built without a ruling: owner and admins.** They alone see
  it, as they alone see members' addresses, which a change of address writes into the log
  (#433, ruling 100); the owner may rule otherwise. The members page shows it in a section of its
  own, closed until it is asked for and read again from its newest entry whenever the team is
  shown afresh: newest first, 50 entries at a time, "Show older" asking for the page after the
  last entry shown (by its id: an entry's id is a version 7 UUID, so the table's key reads the
  entries in the order they were written, and no index is added); no search. The page puts words
  to each action from a fixed table and shows an action it has none for as written, never leaving
  one out. Who acted is the person's name where a member acted (`person`), or an account with a
  membership of the team, live or ended (`user`); "Inferno Racing support" for the operator (a
  team made, a break-glass) and for the support reader, whose login is never read; "the service"
  for a database role (a job, a change made outside the services), which the service answers as
  `database role` with no role's name, since a login can be a person's address. A detail is
  answered in parts, read by the entry's action from the shapes its writers give it
  (`AuditDetails`), and the page puts words to each: a member, a person, an owner or who confirmed
  a guardian's consent by the name of the team's person their id is (a member by the person the
  membership trigger names, else by the account's membership, ended or not; a person's whether
  removed or not), and as "a former member" where the team has none; a removal, whose membership
  is gone, is said to be of the member its detail names; a role as the members list says it; a time (when a membership ends, when a
  guardian's consent was confirmed) in the reader's own clock; a support reason, a support
  reader's reason and a free text (a change of address, its addresses included) as written; "let
  in by Inferno Racing" only in an entry the operator wrote, so that a reason typed by a member
  cannot claim it; and a part of no known shape, or any detail of an action not known, labelled
  "Also recorded", never left out. No id is answered but an entry's own: an id in a text is the
  name of the team's person it is, or "an id". The page says the log goes back 180 days, the
  time it is kept (ruling 39). The statements hold the role as well as the step: sent for an
  account that is no live owner or admin of the active team, the log's and the names' answer no
  row. `signin_role` reads `team.audit_outbox` of every team by a policy of `true`, column by
  column, and the statements bind the team, as for memberships.
- **A team that is not active has no log shown**: the read refuses a team whose status is not
  `active` as the members page is refused, and shows the log again once the status is `active`.
  A purge takes the log with the team's rows (its key cascades from the anchor row).
- **The read takes no lock but the account's share**, so a role changed while it reads can be
  answered once as it was when the read began.
- **A members step that changes something takes its locks in one order**
  (`SignInDatabase.HoldMembersStepAsync`; a change of role and a hand-over take them): every account the step names,
  in the order of their ids, the pass's own shared and the others held (`for no key update`, or
  `for update` where the step changes an address) or shared, where the step only writes a row
  that points at the account (a change of role); the pass read again; **the team's lock**, the
  owner's membership `for no key update`, the one row that every team with members has and that
  signin_role may lock without a new grant (a hand-over's update of the role waits on it, since
  the role's unique index is partial and so takes no stronger lock; a row that points at the
  membership by a key does not); then the actor's membership, shared, with its role.
  The accounts' order keeps two steps that name each other's accounts from a deadlock; the
  team's lock puts every such step of one team in a line, and the guard's and the sign-in steps'
  plain reads of a membership never wait on it. A step that waited on the owner's row while the
  team was handed over finds no row (the row it waited on is no longer the owner's, and the new
  owner's was not when the statement began), so the team's lock is asked once more, and the
  actor's role is read after it, as the hand-over left it (a former owner goes on as an admin).
  Two hand-overs while one step waits can leave the second ask without a row too: the step is
  then refused, and its person asks again. Tested with real concurrency: two steps of one team,
  two actors naming each other's accounts, a hand-over waiting on a step while a key's check
  does not, a step by the former owner against a hand-over.
- **Who may revoke an invitation** (rulings 91 and 93): the owner, any; an admin, any but an
  invitation to be an admin that another made; an engineer, the ones they made; nobody, an
  owner's invitation (the operator's, by `make-team`). A driver, a viewer and a support
  membership revoke none.
- **A step on the page asks twice**: the button stands in the entry, and its press asks once
  more there (for a revocation, naming the address, the role and the person), with a button that
  does it and one that leaves it, which has the focus; one question at a time, no browser dialog.
  The buttons that only begin a step are outlined, in one row for an entry; the one that does it
  is the only red one.
  The page keeps the team's pass in memory for its five minutes. Done, the team is read again with
  it and shown afresh; a step refused, or not sent because the pass is at its end, takes the team
  off the page with the one message and the way to sign in again, since the service does not say
  which.
- **A revoked invitation keeps its address**, which still counts against the address's day
  (`0006`), until the job runner clears it 25 hours after the invitation was made, once no count
  reads it.
- **A revocation against an acceptance** of one invitation: the invitation's row decides, and
  whichever commits second finds it no longer pending, is refused and leaves nothing (an
  acceptance refused so has spent only its ceremony). Tested with real concurrency in both orders.
- **Removing a member** (`SignInDatabase.RemoveMemberAsync`; #434 B4, B8; #443 K8), in one
  transaction: a reader who is no owner or admin of the team is refused on a plain read first,
  before any account is held; the membership is found in the pass's team by a plain read, which
  names its account; the step's locks are taken, that account held `for no key update` as a recovery
  holds it; who acts is named by their person, so the membership's audit row (`membership removed`,
  the trigger's) names them; the membership is read again under the locks, and must still be that
  account's. Then the membership is removed by a statement that says its account and role again and
  never the owner's, one row or nothing; the account's passes for the team are removed, its codes
  for the team used and its sign-ins to the team ended (the guard refuses them at the next request,
  and a later membership of the same person finds them ended); every pending invitation of the team
  that names the person, or is to the account's address as it is now (whomever it names, or none),
  or that the person made (ruling 104), is revoked once, keeping its address, which still counts
  against its day, each with the team's audit row a revocation writes (`invitation revoked`, by the
  actor's person, naming the invitation and its role); and the account's event `removed from team`
  is written, naming the team and not why (the address is in no event and no log line). The person
  stays, and nothing of the account's in another team, nor its own pass, is touched. A support
  membership is removed like any other. A membership whose account is gone holds no account, tells
  none, and has its invitations found by the person alone (those to them and those they made). Every
  step of signing in shares the account's row first, so none runs beside a removal: a code made or
  redeemed while it runs waits, then finds the pass gone, the code used or the membership gone; one
  that ran first is waited for, and its sign-in is ended with the rest. Tested with real
  concurrency: a code redeemed first, a code made and redeemed while the removal runs, members
  removing each other (no deadlock; the owner removes an admin, the admin's attempt on the owner and
  two admins' on each other refused), and the member's own recovery before and after the removal (a
  recovery after it tells the team nothing). On the page the step asks twice, as every step does
  (above), naming the person, the address and what happens.
- **A change of role** (`SignInDatabase.ChangeRoleAsync`) is one transaction: a plain read of
  the pass and of the membership names its account; the step's locks, that account shared beside
  the pass's own, before the team's lock as every account a step names is; the membership read
  again, which must still be that account's, live and this team's; the acting member's person
  named as who acts (ruling 90); one update that states every rule again (the team, the account,
  not the owner's, not a support membership, not the role it has, the new role one of the four, an
  admin's only on the three roles below admin), whose row count must be one; the pending
  invitations the member made that the new role could not make, revoked; and the member's
  account's security event `role changed`, naming the team by its name, both roles and the scoped
  mark taken away, and not who acted.
  The membership's audit row is the trigger's, `membership changed`, naming the acting person; its
  detail shows the mark as it now is. No mail is sent.
- **A member made an admin is no longer scoped** (ruling 103): an admin sees all of the team's
  data. The same update clears the mark, and any other change leaves it as it is; made a driver
  again later, they stay unscoped. A scope is the membership's `scoped` mark alone: no table holds
  what a scoped member may see, so nothing else is cleared, and the scope editor (#438) begins
  from no limit each time someone is scoped again.
- **A lowered role loses the invitations it could not have made** (ruling 104). What a role may
  invite is one rule, `SignInDatabase.RolesInvitedBy`: the owner and an admin, any role but the
  owner's; an engineer, a driver or a viewer; a driver and a viewer, nobody. Under the same locks,
  every pending invitation the member's person made for a role the new role may not invite is
  revoked (`RevokeInvitationsMadeBy`: the team, who invited, never an owner's, still pending),
  keeping its address, each with the team's audit row `invitation revoked` naming the acting
  person and its role, one row each or the step is rolled back. Made an admin, a member loses
  none; another member's invitations are never touched.
- **Nothing else is ended by a change of role.** A pass carries no role and a sign-in holds none:
  `guard.enter` reads the role as each request of the member's begins, so their next request is
  taken as the new role, and a request already entered ends as the role it entered with. Their
  sign-ins, passes and codes stay.
- **Its races**, tested both ways round with real concurrency: an admin demoted while their own
  change waits on the team's lock is refused, since who acts is read after that lock; an admin's
  change of a member the owner made an admin meanwhile is refused, since the membership is read
  again under the locks and the update states the rule again (either alone holds it). Against a
  removal of the same member, both ways round: a change of a member removed meanwhile is refused;
  an admin's removal of a member the owner made an admin meanwhile is refused, since the removal
  reads the membership again under the locks.
- **The page** offers "Change role" in a member's own entry where the reader's role allows it (the
  owner: every member but the owner, a support membership and one whose account is gone; an admin:
  engineers, drivers and viewers), then the other roles; a role pressed asks twice, as every step
  does (above), naming the person and the address and saying what will happen: for a scoped
  member made an admin, that they will see all of the team's data, the limit taken away; for a
  lowered role, that any pending invitations they made for the roles the new one cannot invite are
  revoked, which the page says whether or not there are any, since it does not see them. An admin
  who would make someone an admin is told first that they cannot take it back.
- **Inviting someone by mail** (`SignInDatabase.InviteMemberAsync`; #434 B1, B4, B9), in one
  transaction: a reader who is no owner, admin or engineer is refused on a plain read first; the
  step's locks, holding no account but the actor's (the invitee's, if there is one, is not
  touched); the role must be one the actor's role invites (`RolesInvitedBy`, the one rule a
  change of role holds too), and one of the team's people is named by the owner or an admin alone
  (an engineer's page offers none, and a request from one that names a person is refused), by the
  role read there, so that an admin lowered while the step waits is held to the new one. Then **the counts** (ruling 98; `cloud/SignIn/Invitations.cs`): the
  team's 10 in the UTC day, exact under the team's lock; the environment's day (`MailDay.cs`, 30
  and 6, with the owners and admins told of a break-glass), every team's and `make-team`'s together; and the address's 3 in 24 hours, every team's
  invitations to it. Every invitation made counts whatever came of it but an acceptance, which
  clears the address: a revoked one keeps its address and still counts, so an address replaced
  three times is not invited a fourth (the job runner clears it once it is 25 hours old, past
  the count). The two counts that cross teams read invitations of every
  team (`SignInAcrossTeamsSql`) and take no lock: steps of several teams at once can pass them
  together, by as many as run. Then **an earlier pending invitation of the team to the address**
  is revoked, each with its audit row, where the actor may revoke every one (as "Who may revoke
  an invitation" says); else the step is not done now. **The address must be no account's that
  has a membership of the team**, live or ended (a team holds one membership an account),
  read after those revocations, so that an acceptance of the
  earlier invitation that commits while the revocation waits for its row is seen. **The person**
  is one of the team's who may be invited (not removed, no pending invitation that names them,
  and no membership row at all, live or ended: that is how "no live membership" is read, since a
  team holds one membership a person and an acceptance makes it), named; or made by name. An
  address invited again, its mail lost, should not leave the team two people of one name: where
  the owner or an admin types exactly the name of the person an invitation it replaces names, and
  that person may be invited, the invitation names them and no person is made. An engineer's
  invitation always makes a new person: the database cannot say for certain that a person never
  had a membership (a removal deletes the row, and the audit rows are shipped away), and an
  engineer may not name a former member. **The invitation** names the person and, as who invited,
  the actor's person as read under the locks (never the request's), for 7 days, by a statement
  that never writes an owner's; then the team's audit row `invitation made`, by the actor's
  person, with the role and the person and not the address. Where the step is not done now, all
  it wrote is rolled back.
- **The mail is sent before the commit**, as `make-team` sends the owner's: a send that fails, or
  does not end in 5 seconds, rolls everything back, the revocations included, and answers 503.
  Once the send is begun the asker's going away cuts neither it nor the commit, so that a mail
  sent has its invitation; before, the whole is rolled back. The mail names the inviter, the team,
  the person and the role, with the link to the web app's `/invited` (ruling 101), which enrols
  as the owner's does or, where the address has an account, is accepted with that account's
  passkey ("Accepting with an account" above); the account is refused only where it is a member
  of the team already. No log line, audit row or answer holds the address, the link or its token.
- **Names in the mail.** A member chooses the address and the names, so no name may carry a
  stranger's address or link in our mail: `MailText.LinkRefusal` refuses an @, `://`, and a
  full stop (or U+3002, U+FF0E or U+FF61, which browsers take for one) between a letter or a
  digit and two letters, as a host name has, read with format characters (a soft hyphen, a zero
  width space or joiner) left out and letters by code point, so that `example.` and a zero width
  space before `com`, or `com` in mathematical letters, is refused as the plain one is; a joiner
  that some scripts need passes. `make-team`'s names and a name typed on the
  members page (80 characters at most) are held to it; "J.R. Smith", "Team 2.0", "Racing: Blue"
  and Japanese names pass. A team's, an inviter's or a person's name stored before the rule,
  which nothing renames, does not stop the invitation: the mail says "a team", "a member of the
  team" or "Hello," in its place, and the log says which was left out, never its value. Every
  name is still refused a line break, a control character or a direction mark, and none is in a
  header: the subject is a constant and the recipient the one plain address.
- **Its races**, tested both ways round with real concurrency, each shown to fail with what holds
  it taken away: against an acceptance of the earlier invitation to the address (the invitation's
  row decides: accepted first, the address is then a member's and nothing is made; revoked first,
  the acceptance is refused); against the inviter's removal and the lowering of their role (the
  team's lock: first, the invitation is refused; second, it is revoked with the others the member
  may no longer have); and two invitations to one address, or naming one person (the second
  replaces the first, or is not made).
- **Stated costs**: an invitation made while a change of address to it is confirmed is the race
  named under "Making a team" above. An address an engineer invites again
  makes a new person each time, as one invited again under another name does, and the person of
  an invitation replaced stays, offered among the team's people. A bare IP address in a name
  passes the rule, and some mail programs make a link of it. An invitation an admin made naming
  one of the team's people stays when the admin is lowered to engineer: it was theirs to make, the
  owner and admins see it and may revoke it, and its role is one an engineer gives. The two marks
  ("Who may join" below) are asked on the page and taken by the route: scoped, for any role but
  an admin's (the route refuses a scoped admin, and `0007` holds it), and "they are under 16 and
  a parent or guardian agrees that they join", confirmed then by whoever invites, as any inviter
  does. A scoped member's invitation is always scoped: one not marked so is refused with the one
  answer, by the actor's scope as read under the step's locks (`HoldActingMember`), and the page
  shows the mark ticked and fixed for them, with why; an invitation with no scope to an address of
  their own would otherwise give them all of the team's data. An invitation that replaces another
  has the marks ticked for it, not the other's.
- **The page** offers "Invite someone" below the invitations to the owner, an admin and an
  engineer: the address, a role among those the reader's role invites, and someone new by name
  or, for an owner or an admin, one of the team's people; "Scoped: they see nothing of the team's
  data until someone gives them something to see, which cannot be done yet", not offered for an
  admin and ticked and fixed for a scoped reader, and "They are under 16 and a parent or guardian
  agrees that they join". The page's copy of who invites whom
  (`rolesInvitedBy` in `members.js`) is held equal to the service's by a test. "Go on" asks
  twice, as every step does, naming the person, the address, the team, the role and the marks
  ticked, that the mail goes now and that the
  person opens its link and then uses a passkey to join; an admin who would invite an admin is
  told first that they cannot take it back once the person joins. Before it asks, the page says
  in plain words what is wrong with a name typed (the rules above), and what it already holds of
  the address: an owner's or an admin's page, which holds the members, that it is a member's (and
  then sends nothing); every page, from the pending invitations it holds (an engineer's, only
  their own), that one the reader may not revoke keeps another from being sent, or that those
  they may are revoked when this one is sent. Not done now, the page says the invitation cannot be
  sent now, that the team's invitations for the day may be used up, and reads the team again.
- **Handing the team over** (`SignInDatabase.HandOverAsync`; rulings 92 and 94) is the owner's
  step alone, one step in one transaction: the new owner does not accept, and the former owner
  is an admin from then on. A plain read of the pass and of the membership names its account;
  the step's locks, that account held `for no key update` (what it may do in the team changes,
  so no step of signing in runs beside it) beside the pass's own shared; the pass, which must be
  one the passkey made within two minutes (below); who acts, the owner; the membership read again,
  still that account's, live, this team's and no support membership. Then whether the account may
  own a team; the owner's person named as who acts (ruling 90); the owner's membership made an
  admin's by an update that states it is the owner's, then the member's made the owner's, no
  longer scoped and with no guardian's consent, by an update that states every rule again (live,
  the person not removed, no support membership (which always has an end, so the end's clause
  keeps it out as well), not the owner's, 18 by the birth date), each one
  row or the step is rolled back; and a security event `team handed over` on each account, naming
  the team by its name and the account's roles before and after, and not who acted. The trigger
  writes both memberships' audit rows (`membership changed`), naming the owner's person. The
  unique index of one owner a team refuses a second owner at once, and the deferred trigger a team
  left with none at commit. No mail is sent.
- **An owner is 18** (ruling 94), by the account's stored birth date, on today's date in UTC (one
  born on the 29th of February is 18 on the 1st of March of a year without one). The step reads
  only whether the date is on or before the day an 18-year-old was born, never the date: it is not
  in any answer, log, event or audit row, and the page is told only that the member cannot own a
  team yet, in the same answer and the same log line whether the account holds no birth date or
  a later one. An account with no birth date cannot own a team. No page asks an existing account for
  its birth date yet, so that is nearly every account on staging, and a hand-over there is refused
  as "cannot own a team yet" unless the member's birth date was set by hand.
- **A step that cannot be undone takes the passkey again**: `SignInSql.PassIsFresh` takes a pass
  with more than three minutes of its five left. Every pass lasts five minutes from the passkey
  that made it (`SignInApi.PassLifetime`), and a team's pass ends when its account's does, so a
  team's pass picked from an account's pass four minutes old is refused, whenever it was picked.
- **The former owner's invitations stay** (ruling 104): an admin may invite whatever an owner
  may (`RolesInvitedBy`), so the step revokes none; it asks the same rule as a change of role,
  so that it would revoke what the rule took away.
- **The hand-over moves the team's lock**: the owner's row it holds is an admin's when it commits.
  A step of the team that waited on it takes the new owner's row and reads its actor as the
  hand-over left it (above); a former owner's step that waited is taken as an admin's.
- **Its races**, tested with real concurrency in both orders: two hand-overs at once (the second
  waits on the team's lock, reads its actor an admin and is refused); against the member's
  removal (a removal that waited finds the member the owner and is refused; a hand-over that
  waited finds the membership gone and is refused); against a change of the member's role (a
  change that waited finds the owner and is refused; a hand-over that waited hands the team to
  the role the member now has); against the member's recovery and a change of the member's
  address (both hold the account's row, so they run in a line, and both are made; a confirmation
  of an address would wait even on a hand-over that held nothing of the account's, on the key of
  the member's security event, so with the confirmation first it is the team's lock, free while
  the hand-over waits, that shows the account is taken first); and a step of
  the former owner's that waited (a change of an admin's role, refused once they are an admin; an
  invitation to an address another admin's invitation of an admin is pending to, which the owner
  would replace and an admin may not, so it is not made now, while with the invitation first it
  replaces that one and the hand-over waits on the team's lock and is then made);
  against the deletion of the member's account (a deletion that waited finds the member the owner
  and is answered so, nothing written; a hand-over that waited finds the account gone and is
  refused) and of the owner's (a deletion that waited finds an admin and deletes the account, its
  event of the hand-over with it; with the deletion first, it finds the owner and writes nothing,
  and the hand-over is made); and against an invitation into the team accepted by an account
  that exists (both wait on the team's lock; an acceptance that waited asks for it once more, takes
  the new owner's row and joins). The member's pick of the team waits for a hand-over to them.
- **The page** offers "Hand over the team" to the owner alone, in the entry of every member but a
  support membership and one whose account is gone. It asks twice, as every step does, naming the
  person and the address and saying that they will own the team at once, that the reader will be
  an admin, that only they can give it back, the limit taken away for a scoped member, and that
  the passkey is asked for again. The second press opens the passkey's dialog with nothing awaited
  before it (its ceremony opened when the question was), then makes the team's pass afresh from
  the new account pass, hands the team over with it, and reads the team again, where the reader
  is an admin, and the invite block offers what an admin invites. A member who cannot own a team yet is said so, as a refusal, and nothing changed.

**Support let in by a team** (#434 B9). A team's owner or an admin lets a person of Inferno Racing
see the team, to help with something the team asked about: a viewer, never scoped, with a reason
and an end at most 72 hours away, and ends it early when they wish. The person picked must be on
the operator's **support list**, `operator.support_person` (`0008_support_person.sql`): an account
(a bare id), the name teams are shown, when it was added and when it was taken off; one live row
an account. The team picks from the list and never types an address, so a grant cannot be talked
into a stranger's account, and nobody outside the list can be made an outside viewer with no
invitation (ruling 97). A support person enrols by invitation like anyone (the operator's own team
is enough), signs in at the sign-in host with their own passkey, picks the team, and has a
viewer's web app session; what a viewer sees today is the team's name and their own.

```bash
infra/bootstrap/support_person.sh staging add ADDRESS "NAME"
infra/bootstrap/support_person.sh staging remove ID
infra/bootstrap/support_person.sh staging list
```

- **The list is kept by the command `support-person`** (`cloud/SignIn/SupportPersonCommand.cs`),
  a Cloud Run job of the sign-in service's code under its login, as make-team is (the job set in
  `modules/platform/sign_in.tf`); the script starts it under the operator's login, masks the
  address, and refuses production. `add` takes an account whose address is verified, holds it,
  and refuses one on the list now; `list` prints every row with no address; `remove` takes a row
  off the list and lets that person out of every team at once (below). signin_role may read the
  list, add to it and set `removed_at`, and nothing else; nobody deletes a row.
- **The grant** (`SignInDatabase.GrantSupportAsync`, `POST /api/members/support/grant`), in one
  transaction: the reason (10 to 500 characters, trimmed, counted as the table's check counts them; no control character and no format one, since the team and the audit log read it) and the hours
  (1 to 72) checked first; plain reads of the pass, of the reader's role (owner or admin), of the
  list's row (naming its account) and of that account; the members step's locks with the support
  account held (`for no key update`); the role read again; the list's row read again, shared,
  still live and that account's; the account's membership of the team, live or ended, `for
  update`. A support membership that has ended is removed (its keys are the table's, 0001); any
  other membership refuses. Then, named as the actor's person: the team's person of this support
  person, found by `team.person.support_person_id` (the list's id, a bare one, 0008; not removed,
  and named by no invitation of any state and no membership once the ended one is gone, since the
  web server could set the column on such a person), or else made as "Inferno Racing support (NAME)" with
  that id; it is read under the team's lock, which every grant takes, so a team has one such
  person. Then the membership (`viewer`,
  not scoped, `ends_at` the transaction's start plus the hours, summed in UTC by the database, which
  the table's check holds to 72 hours), and the support account's event `let in as support` ("let in
  to TEAM until …"). The trigger's audit row names the acting person, with the reason and the end;
  a replaced ended row writes its `membership removed` row just before. **Nobody is mailed** (ruling
  15): the team tells support where it asked for help.
- **What ends it**: its end (the guard refuses from the next statement, and the team chooser drops
  the team); "End now" on the members page, which is the removal (`/api/members/remove`: the owner
  or an admin, a support membership being a viewer's; never a break-glass, below), ending its sign-ins, passes and codes there;
  the person taken off the list (`remove`: the account held where it exists, the list's row `for
  update`, the account's support memberships read across teams, each team's lock in team order,
  then, as the operator, every one removed with the account's passes, codes and sign-ins in that
  team and an event `support ended` for each team); the account's deletion; the team no longer
  active. A natural end writes nothing and revokes nothing (the guard refuses by `ends_at` alone): the "made" row says until when. So a grant, whatever it replaces, first ends every pass, code and sign-in the account still holds for the team, as a removal does and in the same order (after the membership, the account held), and a sign-in of an ended grant is never admitted again. An invitation cannot bring such an account back: its acceptance refuses an account with any membership of the team, ended ones included (`MembershipOfAccountOrPerson`). A team cannot extend a
  grant; it grants again after the end. "End now" on support that has ended or was ended by
  someone else is no error for whoever pressed it: the page reads the team again.
- **The page** (the block "Inferno Racing support", to an owner and an admin): Who (the list),
  What they are to look at, For how long (hours, 24 first), then the question "Let NAME see TEAM
  until TIME?" before anything is sent. A support membership is shown as "Inferno Racing support:
  NAME. Why: REASON. Ends TIME." with "End now", labelled from the membership's own columns
  (`support_reason`, and `by_operator`) and named by the list's latest row for the account, never
  by the person's name, which the web server can write; the account's address is shown as for any
  member. A break-glass (`by_operator`, below) reads "Inferno Racing support: NAME, let in by
  Inferno Racing without your team's consent." and "Only Inferno Racing can end it.", with no
  "End now".
- **Races, tested with real concurrency** (`SupportLockTests`): two grants of one account (one
  grants, one is refused); a grant against the person's removal from the list, both orders (never
  a live membership of a person off the list); against the support account's deletion; against
  the actor demoted or removed; and against the support account picking the team, which waits and
  then finds the membership. Every one takes the support account first.
- **A support person's team person is never invited**: the people the members page offers to
  invite again, and the invitation step's own check of a person named by id
  (`InvitablePerson`), leave out any person with `support_person_id`, so no ordinary member
  carries that name. The person stays after its membership ends, for the next grant; an owner who
  removes it (or renames it) through the web server only makes the next grant make a new one.
- **Stated**: the web server may write `support_person_id` as it writes the rest of a person (it
  writes every column of `team.person` but the team). Set on an ordinary person, it hides that
  person from the invitation form and the step, which removing the person already can; cleared or
  changed, it makes the next grant make a new person. Neither changes what anyone may see: the
  label "Inferno Racing support" comes from the membership, which only the sign-in service writes,
  never from this column or a name.

**The break-glass** (#434 B9; #433, rulings 72 and 110). For abuse, security or a legal demand, the
operator lets a person of the support list into a team as a viewer **without the team's consent**,
for 1 to 72 hours with a reason, by a command (or by the master tool's action, which runs the same
command: "The operator's actions" below); the team's owner and admins are mailed, the members
page shows it, the team's audit log has it "by the operator", and the **operator's log** (below)
has an entry the sign-in service can add and never replace. Only the operator ends it before its
time. Not here: a break-glass on a suspended or deleted team (the guard, the chooser and the pick
admit active teams only; a later piece adds those).

```bash
infra/bootstrap/break_glass.sh staging open TEAM SUPPORT-PERSON-ID HOURS "REASON"
infra/bootstrap/break_glass.sh staging end TEAM SUPPORT-PERSON-ID
```

- **The command `break-glass`** (`cloud/SignIn/BreakGlassCommand.cs`), a job of the set in
  `modules/platform/sign_in.tf`, told the operator's log's bucket (`INFERNO_OPERATOR_LOG`) beside
  what every command is told; the script starts it under the operator's login, never prints the
  reason, and refuses production. TEAM is the team's id and SUPPORT-PERSON-ID the list's
  (`support_person.sh list`). The reason is held as a team's grant holds it, and also refused
  where a mail program could read it as an address or a link (`MailText`), since it is mailed.
  What the job prints holds no address and no reason.
- **Open** (`SignInDatabase.OpenBreakGlassAsync`), in one transaction named as the operator: plain
  read of the list's row (naming its account); the support account held (`for no key update`);
  the list's row read again, shared; the team's registry row, shared (`for share`, under the
  sign-in service's right to update a team's status, which `team_status_moves` bounds) and its
  status read under it (active, or refused); the team's
  lock (`HoldTeam`: a team with no owner has none and is refused, as it could take no member);
  the account's membership of the team `for update`: live refuses (the account is in already, by
  the team's grant or a break-glass), an ended support membership is removed. Then the team's
  live owner and admins with a verified address are read, and the day's count checked (below),
  before anything is written. Then the account's passes, codes and sign-ins for the team ended (as
  a grant ends them); a new team person for that support person, never one found as a grant
  finds it (a person the web server can see, it could remove while the opening is under way,
  before the trigger below can see the membership); the membership (`viewer`, not scoped,
  `by_operator`, `ends_at` the transaction's start plus the hours, by the database); the support
  account's event `let in by the operator`, and an event `told of a break-glass` for each owner
  and admin mailed. Last, before the commit, **the log's entry and then the mail**: what fails
  rolls it all back. Every message is composed before the entry is written, so a stored name the
  mail refuses stops the opening with nothing logged. An entry left for an opening rolled back
  names an opening begun; the team's audit log has no membership made for it, and the run's last
  line says so. A team none of whose owner and admins has a verified address is refused. A send
  that fails after another leaves those mailed told of what was not made, and the run says how
  many.
- **The mail** (`cloud/SignIn/BreakGlassMail.cs`; ruling 110), one message to each owner and
  admin: who of Inferno Racing, the team, until when, why, without the team's consent, and that
  only Inferno Racing ends it sooner. **No link.** It **counts against the day's mail**: each
  owner or admin told is counted as an invitation, inside `MailDay.Invitations` (production 30,
  staging 6), from the `told of a break-glass` events of the UTC day, and the environment's count
  of invitations (`SignInAcrossTeamsSql.Invitations`) counts them too; an opening whose
  recipients would pass the day is refused, nothing made.
- **Built without a ruling**, to be put to the owner:
  - The notices share the invitations' ceiling, as no ruling gives them one and rulings 84 and 98
    fix the others. What it costs: a day full of invitations refuses a break-glass until the next
    UTC day, and each owner or admin told is one invitation fewer that day for every team. A
    ceiling of its own takes numbers from another kind, which is the owner's to set.
  - Two openings at once can run the day over: each reads the count before the other commits.
    By how many: the owners and admins of every opening that ran beside another, each its own
    team's, and the invitations made meanwhile (below).
  - The operator's log keeps each entry 180 days, unlocked: #433 gives no figure for it, and 180
    is the team audit log's (ruling 39).
- **Shown only on staging**, after the first deploy:
  - The entry's upload with `ifGenerationMatch=0` under the sign-in service's own token, and that
    `roles/storage.objectCreator` lets it create an entry and refuses a second of the same name
    (the tests answer for Storage with a stand-in).
  - The day's count when openings overlap: two run at once (two operators, or a job started
    while another runs) each read the count before the other commits, so each can pass it. The
    day then runs over by the owners and admins of every opening that ran beside another (each
    mails its own team's), and by the invitations made meanwhile, as invitations' own count
    already can; the script waits for its job, so one operator alone never overlaps.
- **End** (`SignInDatabase.EndBreakGlassAsync`), in one transaction named as the operator: the
  support account held, the team's lock, the account's membership `for update`, which must be the
  operator's and live (a team's own grant is the team's to end, and refused here); it is removed,
  with the account's passes, codes and sign-ins for the team, and the event `support ended`; the
  log's entry before the commit. Pending invitations to the account are not revoked, as a removal
  revokes them: a support person's team person is never invited.
- **The team cannot end it**: the removal (`/api/members/remove`) refuses a `by_operator`
  membership, for the owner and an admin alike, and the page offers no button. Nor can the web
  server shut it out: the guard, the chooser and the pick refuse a membership whose person is
  removed, and the web server may set a person's `removed_at` (it writes every column of
  `team.person` but the team), so a trigger on `team.person` (`person_break_glass_kept`, in the
  policy script) refuses `team_role` a `removed_at` on a person that a live break-glass names
  (`42501`). An ordinary member's person and a team's own grant's are removed as before; once the
  break-glass has ended, its person may be too. Taking the person off the support list still ends
  it, with every other support membership of theirs, and `support-person remove` gives the
  operator's log an entry of each live break-glass it ends (`-ending-<attempt>.json`, as `break-glass end`
  does) before the commit: without a log, or with one that takes no entry, nothing is changed;
  a removal that ends no break-glass needs no log.
- **Races, tested with real concurrency** (`BreakGlassLockTests`): an opening and a team's grant of
  the same account, both orders (the second finds the first live and is refused); an opening
  while the team removes that account's ended membership (it opens after); an end while the
  support account picks the team (the pick then finds nothing, and a pass taken before the end
  ends with it); the web server removing an earlier break-glass's person while an opening is
  under way (the opening's own person is untouched, and its removal refused once committed); a
  stand-in for a team's deletion mark holding the registry row and moving the status (the
  opening waits, then is refused). Every one takes the support account first and the team's
  lock after; the opening shares the registry row between the two, the order a deletion mark
  takes it in (the row for update, then the team's lock), and no grant or step of the members
  page takes that row, so there is no circle.

**The web app's session** (#434 B2 as amended by #433, ruling 83; slice 4). The main site serves
three pages beside its public page: `/app`; `/signed-in`, where a sign-in returns; and `/invited`,
which an invitation's link opens and which starts a sign-in as "Sign in" does ("Enrolling by
invitation" above). The token of
a sign-in lives in the `__session` cookie, which only the server reads; the page holds a mark made
from the token and sends it with every request, and the server answers only when the two agree.
So a cookie planted in a browser from elsewhere signs nobody in to anything: the page did not
make that session and has no mark for it, and a request that carries two cookies is refused
whatever its mark.

| Route | What it does |
|---|---|
| `POST /api/sign-in-host` | the sign-in host's origin, from the compiled table, for "Sign in" and "Members" (`/invited` holds its own table). Reads no cookie |
| `POST /api/session/create` | given the code and the verifier: asks the sign-in service for the token, sets the cookie (`__session`, `Path=/`, 90 days, `HttpOnly`, `Secure`, `SameSite=Lax`, no `Domain`) and answers the mark. **Never reads a cookie**; `400` when the sign-in service refuses, `503` when it cannot be reached |
| `POST /api/session/read` | the team (id and name), the person (id and name) and the role, in one request entered through the guard |
| `POST /api/session/end` | ends the sign-in at the sign-in service and clears the cookie; `503` with nothing cleared when the sign-in service cannot be reached. The guard is not asked |

- **Every route is a POST under `/api`, checked on the route routing matched before its body is
  read**: exactly one `Origin`, the web origin of the compiled table, and `X-Inferno: 1`
  (`Service/ApiRoutes.cs`, the one implementation both services use). Every answer is `private,
  no-store`; none carries an `Access-Control-*` header. The routes exist only where the service
  was told its environment and its database: production's web server has none, and its `/app`
  says the app is not open there yet.
- **The mark** is base64url of `SHA-256("inferno-session-mark-v1\n" || the token's 32 bytes)`;
  only `create`'s answer carries it, and it is not the hash the database keeps (the SHA-256 of the
  32 bytes alone). The page keeps it in `localStorage`; the PKCE verifier and the state are in
  `sessionStorage` from the press of "Sign in", or the opening of `/invited`, until `/signed-in`
  has read them.
- **A tab sends the mark it loaded with** (`web/session.js`). Every tab of the site shares the
  cookie and the kept mark, and another tab can sign out and in as a second team at any moment.
  `/app` sends the mark it loaded with, never the one kept at that moment, and reloads when the
  kept mark is no longer that one, signed out included: told at once by the browser's `storage`
  event; a tab that was asleep (frozen, or in the back-forward cache) is told nothing, so the
  page looks again whenever it is shown and before every request, which it then does not send.
  At a 401 it drops the kept mark only if that is still its own, and otherwise reloads.
  `/signed-in` and `/invited` do not reload: they show no session, and a reload would lose the
  sign-in, or the invitation, in hand.
- **Signed out is one answer, `401`**: no cookie, more than one, a value that is not a token, no
  mark, more than one, a mark that is not the cookie's (compared in constant time), a token the
  guard admits to nothing. Nothing is revoked by a 401. **The cookie is cleared where its
  session has ended** (it answers to the mark and the guard admits its token to nothing) **and
  where two arrived**, one at least planted by another host: while that one lives no request is
  served and the page drops its mark, so ours would be a live token nobody can use or end.
  Every other 401 leaves it as it is (`WebApi.HoldsNone` says why): a tab that has not yet
  reloaded sends its old mark with a new session's cookie, and a clearing would sign the new
  session out, since it lands on whatever cookie the browser holds when the answer arrives.
- **A signed-in request is one read-write READ COMMITTED transaction** that takes `team_role`
  and enters the guard with the token's hash (`Data/TeamDatabase.cs`, the one way in). The
  guard's "refused" is signed out; any other failure of the guard is a 503. The team is what the
  guard resolved, and every statement is given it as `@team`; a request names no team.
- **The web server reaches the sign-in service at the sign-in host's own address** (the compiled
  table's; in staging through Hosting): `/server/token` and `/server/revoke`, with no `Origin`,
  no cookie, no redirect followed, 10 seconds at most, the answer read strictly. A token, a code,
  a verifier and a mark never reach a log.
- **The main site's page headers are on `/app`, `/signed-in`, `/invited` and the scripts and styles only**
  (`firebase.json`): the public page `/` has an inline style and is served as before, with
  `logo.png`, given only the first rule's two headers below.
- **No service worker, on either site.** Every path of the main site that is not one of its files
  goes to the web server, so a web server that was taken over could answer a page of its own that
  registers a service worker for the whole site. In a browser that opened it, that worker would
  answer the site's pages, read what they are given (an invitation's token at `/invited`, the code
  and the state at `/signed-in`, the session's requests from `/app`), and outlast the server's
  recovery until the site's data is cleared in that browser.
  - **What Hosting sends** (read on staging on 2026-12-16): a rule's headers on a file and on a service's answer
    with `200` (`/version`, `/health`); **on an error answer of either service** (`404`, `403`)
    **none at all**; and where two rules match a page, the later rule's header, once (`/app`,
    `/signed-in`, `/invited` and `/app.js` carry the pages' whole policy, `/` `worker-src 'none'`
    alone). So a policy cannot stop the registration: a server that was taken over answers an
    error status with a page whose script registers the worker, and that page carries nothing of
    ours.
  - **What stops it**: a worker's script must come with a `2xx` status, and its
    `Service-Worker-Allowed` sets the most a worker's scope may cover. Every rule of both sites
    gives `Service-Worker-Allowed: /no-service-worker/`, a path of the site that no page of ours is
    under, so a browser refuses a worker over our pages whatever page asks, with a scope given or
    left to the script's folder (Chromium, Firefox and WebKit, against a stand-in for Hosting). It
    is a path and not another origin's address: Firefox reads the path of the value whatever its
    origin. The pages' policy keeps `worker-src 'none'` and the main site's first rule gives it as
    well, for the answers it does reach.
  - **Read on staging on 2026-12-16**, by a route of the web server that answered each of `200`,
    `201`, `203` and `206` with a `Service-Worker-Allowed: /web-server-says/` of its own, which
    it was seen to send when asked past Hosting, and was taken out after the reading:
    - (a) where the service sends the header itself, Hosting's replaces it: each answer through
      Hosting carried one `service-worker-allowed: /no-service-worker/` and nothing of the
      service's, over HTTP/2 and HTTP/1.1, and with the request header `Service-Worker: script`
      that a browser sends for a worker's script;
    - (b) Hosting gives its rules to each of `200`, `201`, `203` and `206`, the four read. No
      other `2xx` was read. A status outside the list, a `404`, carried neither header, as an
      error answer does.

    So the rule is the stop for the four statuses read: no scope over our pages can be given by a
    server that was taken over with a script that comes with any of them.
  - **Open whatever is done**: while it is held, a web server answers every path that is not a
    file, and can run its own script there for anyone who opens it, with the site's storage and the
    session's requests; and a worker registered before the rule was given stays.

  What Hosting sends is read on staging after a deploy:

  ```sh
  for path in / /app /signed-in /invited /app.js /version /no-such-page; do
    echo "== $path"
    curl -sS -o /dev/null -D - "https://staging.inferno.racing$path" | grep -iE '^(HTTP/|content-security-policy|service-worker-allowed|cache-control)'
  done
  echo "== POST /api/session/read"
  curl -sS -o /dev/null -D - -X POST "https://staging.inferno.racing/api/session/read" | grep -iE '^(HTTP/|content-security-policy|service-worker-allowed|cache-control)'
  ```

  Every `200` carries `service-worker-allowed: /no-service-worker/`; `/no-such-page` (`404`) and
  the `/api` route (`403`, with no `Origin`) carry no header of ours.
- **Pages**: no inline script or style, every text from the server put in as text, the fragment
  taken out of the address bar before any request, and `/signed-in` makes no request without a
  kept verifier and a state that matches.

The web app's session on staging, 2026-12-11 (a throwaway team; a headless Chromium 151 with a
virtual authenticator, through the real pages of both sites, nothing stood in for; no real key
yet):

| Asked | Found |
|---|---|
| The main site's header rules | on `/app`, `/signed-in`, the scripts and the stylesheet: all four headers. On `/` and `/logo.png`: none of them (Hosting's own `cache-control: max-age=3600`), and `/` is the file byte for byte. A rule's source matches the clean address. `/index.html` and `/app.html` answer `301` to `/` and `/app` |
| `Set-Cookie` through Hosting | arrives: `create`'s cookie is in the browser's jar as written (host-only, `Path=/`, `HttpOnly`, `Secure`, `SameSite=Lax`, 90 days), and `document.cookie` is empty. A 401's clearing arrives too |
| The whole path | `/app` signed out; "Sign in"; the sign-in page; one press there; `/signed-in`; `/app` showing the team's name, the person and "the owner". `create` `200`, `read` `200`; a reload asks `read` alone. The page keeps the mark and nothing else; no content-policy violation; every API answer `private, no-store` with no `Access-Control-*` header |
| The web server's call to the sign-in service | through Hosting, as built: `create` redeemed the code, `end` revoked the token |
| Signing out | `end` `200`, the cookie gone, the page signed out; `read` with the old cookie and the old mark is `401` |
| A request from another origin | the sign-in page's own content policy stops it in the browser. With that policy lifted, a request from the sign-in host's page reaches the server with the session's cookie (the two hosts are one site to a browser) and is answered `403`; the session is unharmed and still reads. From a program with no `Origin`, `403` |
| **A second `__session`, written for `.staging.inferno.racing` as a sibling host could, while signed in** | both cookies reach the server and `read` is `401` ("more than one session cookie"); the 401 clears our own cookie, so **the live session is ended in that browser** (its token is not revoked; nothing else holds it, and it ends after 30 days without use). The planted cookie signs nobody in |
| Signing in again while the planted cookie lives | `create` `200` and a new cookie, then `read` `401` and the cookie cleared again: **nobody can sign in in that browser until the planted cookie is gone** (it was given an hour's life here; a planter chooses). The same with the planted cookie on the path `/api`, and with it planted before any sign-in |
| With the planted cookies removed | signing in works at once |

What ruling 83 stated as the cost holds as measured, and is a little more than its wording: a
sibling host can keep someone from signing in until its cookie is cleared, and can also end a
session that is live. It cannot sign anyone in to anything. The page does not yet say why a
sign-in led back to "signed out" (a stray `__session` cookie for the site's parent domain is the
one cause found); telling the person so is owed.

**A real person on a real key, staging, 2026-12-11** (the slice's own measurement; the team
"Inferno Racing Staging", made by `make-team`, its owner enrolled by the invitation's link):

| Asked | Found |
|---|---|
| Enrolling in Firefox 162 on Windows, the passkey kept by LastPass's extension | **refused twice**, after LastPass had saved the passkey each time: `accept` `400`, the page saying the passkey could not be saved. The passkey library refused the answer because it came without `clientExtensionResults`: the page sent the credential's own `toJSON()`, and the object an extension hands back in the browser's place writes it with that member left out. The headless walks could not see it (Chromium's own answer is whole). Each refused try left a passkey in LastPass that the server does not know, since every opening of an invitation makes a new user handle |
| The same, with the page filling what `toJSON()` leaves out (`credentialJson` in `common.js`; `just cloud-pages-test`) | enrolled at the first press, with the same link: a refusal by the library leaves the invitation open |
| Signing in at `/app` in that browser | twice: `create` `200`, `read` `200`, the team, "CMD" and "the owner" shown; a reload stayed signed in; signing out ended it (`end` `200`, the token revoked) |
| Signing in on an Android phone, Firefox 161, with the one passkey enrolled | signed in and out the same way, the passkey handed over by LastPass's Android app (synced there; nothing was enrolled on the phone) |
| An invitation's page left open for an hour | asked for a new ceremony every four minutes, a row each time: the sweep owed before production's switch is what clears them |
| The old tab, after the invitation was accepted | `open` `400`: used |

No Safari, no iPhone and no hardware key has been tried.

**The support reader** (#434 B9, the operator's third way into a team's data; #433, rulings 79
and 81): a read-only role that depends on neither the sign-in service nor the web server.

- Its login is made by hand, `infra/bootstrap/support_reader.sh make staging` (the account
  `gcloud` is signed in as, or an address given; `remove` takes it away): a Cloud SQL user of a
  person's Google account. The database knows it by Cloud SQL's own mark, the role
  `cloudsqliamuser`, and not by a name: no address is in the repository, the state or an
  environment's settings. It is in the build's log, where `guard` names what it changed.
- The next deploy's `guard` gives that login `support_role`, **only while exactly one login
  carries the mark**; with two, neither has the role and the catalog test refuses the release.
  Every login that carries the mark is held to what holds the others (one connection, nothing
  inherited from a role it is given, no stored setting, no attribute). The right to connect is
  given to the mark itself, so the login holds no right by name and nothing of ours keeps it from being dropped (`remove`
  through Cloud SQL's API, measured on staging); one
  made by hand can therefore connect before a `guard` has seen it, and reaches nothing: no
  schema, no role. Made between two deploys of one roles script, the login is a
  change by hand like any other: the next run's `guard` dresses it, says so and fails once, and
  the run started again passes. Made just before a release that changes the roles script, it is
  the release's.
- `support_reader.sh sql staging` signs in as the reader: it starts the Cloud SQL Auth Proxy
  (the instance accepts no other connection), on the person's own `gcloud` login, and runs `psql` with
  `gcloud`'s database login token as the password (`cloud-sql-proxy` and `psql` on the PATH; the sign-in lasts an
  hour, as an entry does). Inside: `set role support_role`, then
  `select guard.support_enter('<team>', '<the reason>')` **in a transaction of its own,
  committed**, then read. An entry names one team, in any state (a team being deleted among
  them, until it is purged: #433, ruling 109), with a reason of 10 to 500 characters; it writes the team's audit row (which says a support reader, never who), lasts an
  hour, and is ended by a later one. Nothing is read in the transaction that enters, so the
  audit row cannot be rolled back after reading. Every team table carries the reader's policy
  with no line written for it; the reader has `select` on the team tables, without a token's
  hash, and no other right anywhere, so the database refuses every write of its own.
- **Not built, and why** (ruling 81): B9 has the login reachable only after a time-limited grant
  to the owner's identity. The project's Owner already holds the rights to reach and sign in to
  the database and cannot carry a time condition, so while the one identity is Owner the grant
  would add nothing. The grant, its record and its alert come with #442, which makes an identity
  that is not Owner.

Row-level security is on and forced on every team table, and no statistics are gathered on a
team table's columns or on an expression of one of its indexes (#433, ruling 55; the target is
set in the transaction that makes the table, so none are ever gathered. A target raised by hand
is put back by `guard`, which does not clear what an analyze gathered in between: that is
cleared by hand, `pg_clear_attribute_stats`). The tests hold all of this on a real PostgreSQL 18 with
no statement of the web server's ("the database alone", #443 K10.4): for every table of `team`,
by name from the catalog, a request entered for one team sees no row of another and no statement
it sends reaches one.

The other half is "the server alone" (#443 K10.4; `cloud/Tests/ServerAloneTests.cs`): every
statement of the build, run as the role that sends it (the web server's through the guard's entry),
with row-level security switched off and not forced on every team table, found from the catalog,
in the tests' throwaway database only. Two teams are planted whose rows in every team table have
the same ids and other contents, and each statement has one sample: its arguments and what it must
answer or write. The samples are in `cloud/Tests/ServerAloneSamples/`, a file for each part of the
build, which one test gathers. A run must answer what its sample says, as it did with the policies
on; answer no value that only the other team's rows hold; leave the other team's rows as they were;
and reach a row: an error, or no rows, fails. A statement of the file that crosses teams by design
is held to its account instead: nothing of another account's. The sign-in service's policies let it
reach every team's memberships, invitations, people and anchor rows, so there the statement's own
binding is the only fence. Statements written unbound on purpose, kept in the tests, must be caught
on the same world. When it fails: a statement with no sample is given one, in its part's file or a
new one, and the rows it needs are planted in `TwoTeams` (a new team table needs rows of both teams
under the same ids there); a statement that shows or changes the other team's rows is bound to
`@team` (or to its account) in the statement itself, never by changing the sample to what it
answered.

| The failure issue names | It means | Do |
|---|---|---|
| `guard` | a role was changed between deploys and is put back; nothing else moved | open the build's link: the log names what was changed. Re-run the workflow on GitHub |
| `guard`, twice running | the script and the instance disagree about what is there | a fix to the script, merged |
| `guard` or `migrate`, "the database refused (53300 too many connections for role …)" | two runs reached the step at the same moment: each login of a step has one connection | re-run |
| `guard`, "the grants and policies were not as the last run left them" | a grant or a policy was changed between deploys and is put back | the same: the log names it. Re-run |
| `migrate` | nothing changed; the old revisions are serving | a lock: re-run. A bad file: a new merge; in production a new version, since a tag cannot move |
| `guard` or `migrate`, "Refused (…) while putting right …" | a statement of a script was refused by the database; nothing changed | the log names the rule and the statement. A fix to the script, merged |
| `guard`, naming the support reader's login (`grant support_role to …`) | the reader's login was made, or changed, between deploys; it is dressed or put back | re-run. Expected once after `support_reader.sh make` |
| `migrate`, "a role in cloudsqliamuser that is not the support reader's one login" | a second person's login exists on the instance; neither has the reader's role | `support_reader.sh remove` the one that should not be there, re-run |
| `migrate`, "the catalog test refuses the database" | the database holds something on no list: made by hand, by Cloud SQL, or by this release's file. Nothing changed, and it is still there | the log names each finding. Made by hand: take it away under the owner's login, re-run. Cloud SQL's, or the release's: a change to the list or the file, merged |
| `check`, with `/health` answering 503 | a new revision cannot sign in to the database; it got no traffic | the service's own log says why (Cloud Run, the revision tagged `candidate`) |

A staging commit whose run failed at either step has no `staging-` tag, so it cannot be released.

**Measured on staging's instance, 2026-12-10** (#434, "measured first on the real instance").
Read from the runs' own logs; the two marked *probe* were asked by a temporary step that went
through the pipeline and was removed in the next commit.

| Asked | Found |
|---|---|
| The instance is made inside a build's 30 minutes, and a second plan is clean | made in 14 minutes, the whole run 18; `settled` found nothing to change, then and in every run since |
| A service account makes roles with no password | yes. The setup login is in `cloudsqlsuperuser` by OpenTofu's `database_roles`; Cloud SQL also gives it the rights to make roles and databases itself. The first `guard` made the role, the memberships, the schema, the grants and the limits: 12 changes, and the next run found nothing to change |
| Cloud SQL's admin role may change a login its API made | yes, without holding the login: PostgreSQL itself would refuse. *Probe:* that reaches the setup login's own limit too, as the admin role and as itself, so every login has a limit |
| The token as the password, through the driver's callback | yes, through Cloud Run's socket; no TLS of our own (ruling 77). The token is asked for with the one scope that signs in to a database; that the token given is that narrow was not checked |
| Sign-in time on the shared core | 0.5 to 0.9 s for a job's first connection (the token, the proxy, the check of the token) |
| Usable connections out of 25 | **19, not the plan's 22, by arithmetic on what was read:** PostgreSQL keeps 3 for superusers, and Cloud SQL's own agent held 2 to 3 of the other 22 all the time (3 at every run; 2 to 3 over three hours of Cloud Monitoring, which did not include the nightly backup). Nothing filled the instance to see the refusal. The four logins hold 18 at most, and what bounds them is each login's limit: real pools were never loaded through a rollout. Seen at a run: one connection for each service, one for the step |
| A failed job fails its step | yes: the step reads the execution's own count (one task failed), the run stopped there, nothing was deployed, and the failure issue named `guard` |
| The guard's record of the script behaves as on a laptop | *probe:* yes. With the role `migrator` allowed by hand to make a database, the next run's `guard` said what it found, took it back, and failed; the same run started again passed and closed the issue |

**Read from the instance for slice 3's lists, 2026-12-10** (one run of the guard printed the
whole of what the instance holds; the printing is removed):

| Asked | Found |
|---|---|
| Which roles are the instance's own | sixteen: fifteen whose names begin `cloudsql`, and `postgres`. One superuser, `cloudsqladmin`, which also passes row-level security; nothing else does. `cloudsqlagent`, `cloudsqlimportexport` and `postgres` are in `cloudsqlsuperuser` beside the setup login |
| What every login is a member of | `cloudsqliamserviceaccount`, by Cloud SQL's API, inheriting. That role is a member of nothing |
| A login can be taken out of it | no: "grant or revoke of role cloudsqliamserviceaccount is not allowed" |
| A login can be told to inherit nothing | yes (asked and undone; since PostgreSQL 16 that sets the default for later grants only) |
| Who a membership is recorded as given by | `cloudsqladmin`, whoever gave it, and the maker of a role holds it only by a grant of its own |
| Schemas, default access, extensions, functions | `public` is the database owner's, with use for everyone and all of it for `cloudsqlsuperuser` by name; no default access; `plpgsql` and no other extension; no function outside the system's |

**The first tables on the instance, 2026-12-10** (slice 3; read from the runs' own logs):

| Asked | Found |
|---|---|
| The roles of slice 3 are made by the setup login, which holds none of them | yes: three roles, three schemas, the memberships and the logins told to inherit nothing, 14 changes, no refusal; both services went on signing in |
| The first file and the policy script apply in one run, on an instance that had run the script before it had a table | yes: the first pass made the functions and the default rights, `0001` applied, the second pass gave the eight tables everything, 97 changes in all; the catalog test passed and the database is at version 1 |
| The same commit run again changes nothing | yes, in both steps: `guard` asked the policy script's questions as Cloud SQL's admin role over the real tables and found nothing to change, `migrate` likewise, and the catalog test passed again |
| Cloud SQL's own connections across a backup | 2, and 3 for one minute of an on-demand backup (the instance was made that day, so no nightly backup had run): 19 of the 25 stay ours |

**The support reader on the instance, 2026-12-10** (slice 3; the logs name the login, so this
is told and not quoted):

| Asked | Found |
|---|---|
| The right to connect can be given to Cloud SQL's own role for people | yes, by the setup login, at the release's `guard` (Cloud SQL refuses a change to who is in its roles, not a right given to one) |
| A person's login made through Cloud SQL's API carries the mark with nothing of ours done | yes: the next `guard` found the login by `cloudsqliamuser` alone |
| The setup login may dress a person's login | yes: the support role, the limit of one connection and "inherits nothing", three changes |
| Made between two deploys of one roles script | as designed: that run's `guard` said the three changes were made by hand and failed, the failure issue named `guard`, nothing was deployed; the same run started again passed, with the catalog test passing over the reader's login, and closed the issue |
| The release before the login existed | passed with nothing said of a reader: production's state |
| The reader signs in and runs SQL (`infra/bootstrap/support_reader_check.sql`, under the owner's `gcloud` login) | yes, every line as the file expects: in `cloudsqliamuser` (inherited) and `support_role` (set only, not inherited); limit 1, no attribute, no stored setting; it connects by the mark and holds no right by name; alone it reads no team table; it cannot take `team_role`, `signin_role`, `migrator`, `guard_owner`, Cloud SQL's admin role or another login; as `support_role` with no entry the guard answers no team and each of the four team tables shows 0 rows; an entry for a team not in the registry is `guard: refused`; four writes on a team table, `account`, `operator` and `guard.team_id()` are refused |
| How the sign-in is made (cloud-sql-proxy 2.18.2) | the proxy on `gcloud`'s own login (`--gcloud-auth`) and the database on `gcloud sql generate-login-token` as the password. The proxy's automatic database sign-in cannot be used with `--gcloud-auth` (refused at start), and given the two tokens instead it starts and every connection times out after 30 s |
| `remove` through Cloud SQL's API, with the login dressed (in `support_role`, its limit set) | the login is dropped with nothing of ours undone first; the next deploy passed with nothing said of a reader. Made again, one run failed at `guard` with the same three changes and the run after passed |
| An entry that succeeds, on the first team `make-team` made on staging (a throwaway one) | before it the reader saw no row; a reason of five characters was refused; the entry, in a transaction of its own, was taken; from the next statement the guard answered that team and the reader saw its rows (the anchor, the owner's person, the pending invitation, and two audit rows: `operator`, `team made` and `support reader`, `support reader entered`); the invitation's token hash, a write, and the registry and the entries in `operator` were refused |

Owed: the time-limited grant (#442; #433, ruling 81).

Moved to later slices by the owner (2026-12-10), with what each needs: the support reader under
the owner's raised identity to slice 3, which makes its policy; the request's `Host` and the two
`__session` cookies in a real browser to slice 4, which makes the sign-in pages.

A service's `/health` signs in under its own login and asks the database for nothing more
(`select 1`). It does not read the version table and will not: the web server's role is given
nothing in `operator` (#434 B4), and a run reaches `deploy` only after `migrate` has committed.

One thing found that was not asked: an apply cannot change what a deployed service's revisions
carry ("Rules for changes", below; #485).

**Staging's database was reset once, on 2026-12-11** (#433, ruling 80; it held dry-run teams
and no real account), just before the first real person enrolled. From that enrolment on it is
never reset: a correction is a new numbered file. As it went, which is also what a new
environment's first run does with the roles already there:

| Step | Found |
|---|---|
| `gcloud sql databases delete inferno` while the services had been asked within a quarter of an hour | refused: "being accessed by other users". The services' idle connections stay until Cloud Run stops the instances. Refused, it changes nothing |
| The same, a quarter of an hour after the last request | dropped; `/health` then answers 503 until the next run |
| The next commit's run | `infra` made the database again (found gone at the refresh); `guard` found "owner cloudsqlsuperuser, access the defaults", made 11 changes (the four schemas, the two revokes, the five rights to connect) and called both scripts new; `migrate` applied the three files and 161 changes of the policy script; the catalog test passed; version 3. The roles, their memberships and the logins' limits were never touched: an instance keeps them |
| The run after | nothing changed |

Every record of a run is a table in the database, so nothing survives a drop to make `guard`
read the missing schemas as changed by hand (`PolicyTests`, "a database dropped and made
again").

## The ledger

A bucket, `<project>-ledger` in Tokyo (`modules/platform/ledger.tf`, behind the switch; #434 B8,
K8), for the record of what was deleted for good and when: ids and times, never a name or an
address. After the database is restored from a backup, the deletions it records are made again.
The job runner writes a team's entry before it purges the team ("The job runner" above), and its
account is the bucket's one member in OpenTofu (`jobs.tf`, `roles/storage.objectCreator`): it may
add an object and do nothing else there, never read, replace or delete one. An upload names its
object only where none has the name (`ifGenerationMatch=0`), with the job's own token from the
metadata server (`cloud/Data/Ledger.cs`, no package); Storage answers 412 where one has. Reading
the entries back, for the replay after a recovery, is not built: the role to read one comes with
it. A grant made on the whole project reaches this bucket too: the role Google gives the old Cloud
Build account carries rights on every object, and the bootstrap leaves that account one right of
it ("Made once by hand", step 1b). It is reached by IAM alone, and is never public whatever a rule
grants. What only staging can show: that Storage answers the job runner's account 412, not 403,
for a name that is there, with the one role.

- **A team's entry**: `team-purged/TEAM-MARKED.json`, the team's id and the time of its mark, holding
  the kind, the team, when it was marked and when its 14 days ended, who marked it (an account's
  id, or `operator`), when it was written and by which execution.

- **Every object is kept 365 days** (a retention policy). Until then Storage refuses to delete or
  replace it. An entry written by mistake therefore stays: it is answered by a later entry. The
  bucket cannot be deleted while it holds an object, so once one is written a plan that would
  remove it (the switch turned off, the resource renamed or taken out) fails at the apply;
  OpenTofu is told never to empty it first.
- **Why a year.** The ledger has to outlive every copy of the database that can be restored, and a
  backup that holds a purged thing is gone 30 days after the purge (#434 B8; #443's vault keeps 14
  locked days, the copy off Google Cloud 28). The period is raised before any copy is kept longer
  than that. It is not longer than needed either: keeping the ids of deleted accounts and removed
  people longer is a cost.
- **The policy is not locked**, which is a way out of a mistake and also a limit: the pipeline (so
  any change merged and released) and the owner's login can take the policy away and delete
  entries. Locking cannot be undone: afterwards the period can only grow. Even locked, the bucket
  goes with its project. Against a held owner the protection is to be the vault (#443 K7): a
  separate project, with an owner, a billing account and hardware keys of its own, that keeps a
  replica of the ledger. It is designed and not built (#435); until it exists there is none.
  Whether to lock production's is decided at production's switch.
- **Each entry is deleted the day after its year** (a lifecycle rule at an age of 366 days), by
  Storage itself: a retention policy keeps an object from going early and deletes nothing. The
  rule's age and the retention period come from one value in `ledger.tf`, so that neither is raised
  without the other, and the rule never meets an object still under retention. Soft delete is at
  Storage's default, so a deleted entry can still be brought back for seven days more. The vault's
  replica (#435) will need the same rule when it is built.
- The pipeline makes it as the project's owner (`bootstrap.sh`), and Storage's API is the one
  the bootstrap turns on for the state bucket, so nothing is granted for it. Staging's
  Organization policies in effect limit no retention period, soft delete or location. Production's
  have not been read: `bootstrap/policies.sh production`, under the owner's login, shows them, and
  one that limits retention periods would refuse the apply that makes the bucket.
- It holds a few kilobytes: nothing a month.

## The operator's log

A bucket, `<project>-operator-log` in Tokyo (`modules/platform/operator_log.tf`, behind the switch;
#434 B9, #443 K2), for what the operator did to a team by command: today the break-glass's
opening and end (by `break-glass end`, by `support-person remove`, or by the job runner's purge of its team), one JSON object each (`break-glass/<membership>-opening.json`, `-ending-<attempt>.json`: an end
rolled back after its entry was written is run again under a new name, as an entry is never replaced)
with the action, the team, the support person, the account, the membership, when, the end and
the job's execution; and `delete-team`'s mark and restore of a team with no owner
(`team-delete/<team>-mark-<attempt>.json`, `-restore-<attempt>.json`, every run under a name of
its own) with the action, the team, when it was marked, when its 14 days end, the attempt and the
job's execution: ids and times, never a reason, a name or an address. And each action of the
master tool's that the job `operator-action` takes (`actions/<action>.json`, written before its
step: the kind, the operator, the key that approved it, the team, the support person and the hours
where it names them, when it was asked, approved and taken, the execution, and the command's own
words where it refused one at its taking), so that every operator's actions are here, whichever
operator reads the tool. An entry is written
before its transaction commits, so it names an act begun: the team's audit row (the membership
made or removed, or the team marked or restored, "by the operator") says whether it was made, as
the run's last line does.
Reached by IAM alone, never public.

- **The sign-in service's account may create objects and nothing more**
  (`roles/storage.objectCreator` on this bucket): it neither reads, replaces nor deletes an entry.
  The job runner's account has the same role on it, and nothing more (`jobs.tf`), for the
  endings its purge writes (`cloud/Data/Ledger.cs`, the same upload). So a runner taken over
  can add false entries, as a sign-in service taken over can, though neither can replace or
  delete one. An entry does not name its writer: telling the runner's from the sign-in
  service's needs Storage's data-access logs, which name the account of each upload and which
  this setup does not switch on.
  Each upload names `ifGenerationMatch=0`, so a name taken is refused (`412`) rather than
  written over (`cloud/SignIn/OperatorLog.cs`), with the program's own token from the metadata
  server; no package is added.
- **Every entry is kept 180 days**, as the team's audit log keeps its rows (ruling 39), where the
  same break-glass is seen with its reason; one lifecycle rule deletes each the day after.
- **The policy is not locked**, as the ledger's is not: until it is, the pipeline and the owner's
  login can take the policy away and delete entries, so the log is evidence against everyone else
  and not yet against the owner. Locking cannot be undone; whether to lock production's is the
  owner's question at production's switch. A break-glass made around the command (the owner
  acting as the sign-in service) leaves no entry, until #442 splits the identity.
- It holds a few kilobytes: nothing a month.

## The master tool

The operator's service (#434 B9; slice 8): `cloud/Master/`, the Cloud Run service `master` of the
one image (`modules/platform/master.tf`, behind the switch). It serves the pipeline's two routes
and its own page itself (`MasterPages.cs`, the files of `cloud/Master/pages/` compiled into the
program), under the sign-in host's headers, and its JSON API (`MasterApi.cs`): an operator's
enrolment, sign-in with a security key, and their keys. It signs in to the database as `master@…`
(the table of logins above), and its one command, `master-enrol`, lets an operator's first key in.

- **Behind Identity-Aware Proxy, on its own `run.app` address.** IAP is on the Cloud Run service
  itself (generally available since 2026-03-13; no load balancer, no charge), with Google's
  managed OAuth client, which admits identities of the project's Organization only. Ingress is
  all and Cloud Run's invoker check stays on, with IAP's agent the one invoker: a request that does
  not come through IAP is refused twice. There is no Hosting site and no custom domain in front
  of it, and one instance at most.
- **Who may pass.** A person is granted by hand, on the master service alone, with
  `infra/bootstrap/master_access.sh grant|revoke staging|production [ADDRESS|ask]`, which takes
  the address in lower case (as IAM prints it) and never prints it; for someone else's, `ask`
  makes it ask on the terminal, since an address given as an argument stays in the shell's history: no person's address is in the repository or in OpenTofu's state. The project's
  Owner role does not pass IAP (it holds no `iap.webServiceVersions.accessViaIAP`), so the owner
  needs the grant too.
- **The pipeline's check through IAP.** The `iap` output lists the services behind IAP. `check`
  first asks such a revision with no token and fails unless IAP itself refuses it: a 401, a 302 to
  Google's sign-in, or an answer that carries IAP's header `x-goog-iap-generated-response`. Cloud
  Run's own invoker check answers 403 to a request with no token as well, which would show only
  that the revision is not public, not that IAP holds it. Then it
  asks it with a JWT the pipeline's account signs for the revision's address
  (`gcloud iam service-accounts sign-jwt`, audience `<address>/*`, 15 minutes; `authorization` in
  `lib.sh`); `traffic` asks the service's address the same way. The token is in a file of the run
  alone and never on a command line or in the log. An identity token would not do: with the
  managed client IAP takes one only for a client ID on an allow-list or of a client of one's own,
  and Google names no place to read the managed client's ID. So `master.tf` grants the pipeline
  IAP's web user role on the service, and the right to sign as itself on its own account: Owner
  carries neither `accessViaIAP` nor `iam.serviceAccounts.signJwt`. Signing as itself is also what
  domain-wide delegation rests on: were a Workspace administrator ever to authorise the pipeline's
  OAuth client ID for delegation, the pipeline could sign in as any user of the domain. It must
  stay unauthorised; that list (the Admin console's Security, API controls, Domain-wide
  delegation) is the owner's to look at, and nothing here can read it.
- **The relying-party ID is the service's address.** `run.app`, `a.run.app` and
  `<region>.run.app` are on the public suffix list, so each service's address is a registrable
  domain of its own: a passkey for the master tool is made for that one host and used there alone,
  and nothing else on `run.app` (the sign-in service's address, a tagged revision's) can ask for
  it. The service's name and region are therefore not to change once a key is enrolled. Measured
  in Chromium 160 and Chrome 159 at a desk (2026-12-17), with a virtual authenticator, the
  addresses resolved to a local server with a certificate of its own:

  | Page's host | Asked for | Result |
  |---|---|---|
  | `master-<number>.asia-northeast1.run.app` | create, relying-party ID the host, or none given | made |
  | the same | create, `asia-northeast1.run.app` or `run.app` | `SecurityError` |
  | the same | get, the host | signed, the origin the host |
  | `tag---master-<number>…` (a tagged revision) | get or create, the master host | `SecurityError` |
  | `signin-<number>…` (another service) | get, the master host; create, `asia-northeast1.run.app` | `SecurityError` |
  | `master-<hash>-an.a.run.app` (the older form) | create, the host / `a.run.app` | made / `SecurityError` |

  Not measured: a hardware key's enrolment through IAP on staging, and Safari's and Firefox's
  answers (below, what staging shows).
- If IAP cannot hold it, the runner-up is `gcloud run services proxy` to a service with no public
  ingress, reached on `localhost`.
- **What the pages say, and what staging measures.** Read from Google's pages on IAP for Cloud
  Run (`run/docs/securing/identity-aware-proxy-cloud-run`, `iap/docs/authentication-howto`,
  `managed-oauth-client`, `sharing-oauth-clients`, `managing-access`, `enabling-cloud-run`):
  the signed JWT and its audience, the role that lets a caller through, IAP's agent as the
  service's invoker, the managed client's Organization-only rule, and that IAP holds every ingress
  path, the `run.app` address included. They name no annotation that holds the managed client's
  ID. They are silent on, and the first staging run measures: a tagged revision's address as the
  JWT's audience; whether `iap_enabled` needs `launch_stage = "BETA"` at the pinned provider;
  whether the second plan (`settled`) is clean with IAP on and the access rule under the project's
  number; that `gcloud config get-value account` in Cloud Build names the pipeline's account;
  whether a principal with `run.routes.invoke` on the project (Owner, Editor) reaches the
  `run.app` address around IAP with a plain ID token (the pages make IAP's agent the one invoker,
  and say nothing of a grant on the project); whether IAP's refusal of a request with no token is
  one `check` takes for IAP's; and how long the new grants take to be honoured.
- **If the first run that has it fails.** Nothing is done by hand either way: the services keep the
  traffic they had, and OpenTofu's state holds what the apply made before it stopped.
  - The `infra` step, on the agent's or the pipeline's grant not yet honoured: a re-run of the
    workflow on GitHub; the apply makes what is missing.
  - The `infra` step refused by Cloud Run or IAP (the launch stage, the access rule's project),
    `settled` finding a change, or `check` refused by IAP: a re-run fails the same way, and every
    later run of staging with it. Revert the commit: the revert's run destroys what the apply made
    (the service, its account, the three grants), leaving IAP's API on and its agent, which cost
    nothing. The fix then comes back as a new commit.


**Operators' accounts and sign-in** (slice 8, piece B2; #433, ruling 112: the owner's two
physical security keys, one in use and one to spare). The master tool's accounts are its own, in
`operator` (`cloud/Schema/migrations/0011_operator_accounts.sql`), and share nothing with the
users' but the passkey library:

- **Tables.** `operator_account` (a name, live names unique), `operator_credential` (a key in place
  1 to 4 of its operator; a key that may be copied to another device cannot be written),
  `operator_enrolment` (a token's SHA-256, good for 15 minutes), `operator_session` (a token's
  SHA-256, 10 minutes) and `operator_ceremony` (the library's state, 5 minutes; what it names is
  held by its kind). The tool writes when each was made and when it ends, from its own clock (the
  statement check admits no `now() + interval` in a statement), and a check holds the end to the
  row's own start, so no row is written to last longer; whether it has ended is read against the
  database's `now()`. A service clock ahead of the database's would lengthen each by the gap;
  Cloud Run's and Cloud SQL's clocks are both Google's.
- **The first key: `master-enrol`.** `infra/bootstrap/master_enrol.sh staging "NAME" [replace]`
  makes a token on the operator's machine, starts the job (`master.tf`; the master tool's code,
  account and login) with the name and the token's SHA-256 alone, and once the job says the
  enrolment is made prints the link, `https://master-…run.app/#enrol=TOKEN`, nowhere but there. The
  link opens once, within 15 minutes, and a later enrolment closes it. The page takes the token out
  of the address bar before anything else. An operator who has keys is enrolled again only with
  `replace`, the way back when both are lost: the keys are removed and the sessions ended in the
  same transaction. Whoever holds the project's Owner role can run the job, and the Owner can do
  anything in the project already (#433, rulings 79 and 81): the tool adds no way round that.
- **Keys.** WebAuthn with the service's host as the relying-party ID (above; compiled into
  `cloud/Service/Deployment.cs` as `MasterRelyingPartyId`, beside `MasterOrigin`), the origin
  matched exactly, never in a frame; the user verified (the key's PIN); the credential
  discoverable, so that signing in names nobody; no attestation asked for. A credential the
  authenticator says may be copied to another device (backup eligible: a synced passkey) is
  refused (what that proves is below). An operator has four keys at most and must have two before the tool does anything else: until then
  its home page shows the keys and asks for the second (`KeysBeforeAnything`). A further key is
  added in a session under a touch of a key the operator has: an assertion by one of their keys,
  then the new key's registration, each a ceremony bound to the session.
- **IAP's assertion first** (review of B1; the condition before the tool has any power). Told its
  environment, the service takes no request, its page and the pipeline's two routes included,
  without the JWT IAP signs for it in `x-goog-iap-jwt-assertion` (`cloud/Master/IapAssertion.cs`),
  checked as Google's page on signed headers says: ES256 under a key of IAP's published set
  (`https://www.gstatic.com/iap/verify/public_key-jwk`, fetched when first needed and kept an
  hour; Google is asked at most once a minute, for an id the set lacks or after a failure; a
  failure, ten seconds without an answer or a document with no P-256 key included, leaves the set
  kept in place and is answered 503, Google's fault and not the caller's), the signature that key's, the
  issuer `https://cloud.google.com/iap`, the audience the service's own
  (`/projects/<number>/locations/asia-northeast1/services/master`, `MasterIapAudience` in
  `Deployment.cs`, beside the origin it names the same project of), issued no later than now and
  not expired, 30 seconds of skew either way, and lasting no more than IAP's ten minutes. The
  caller is taken from it alone. Anything else is answered 403 with nothing more, and the log says
  why without the address. An enrolment's or a sign-in's session is logged with its account and
  IAP's subject (`sub`, Google's stable id of the identity), not the address. Nothing binds an
  operator's account to that subject, and no piece planned so far does: any Google identity IAP
  lets through may use any operator's key it holds, and the log is the only record of which did. A service account's assertion (the pipeline's, for its check) reaches
  `GET /health` and `GET /version` alone. A request that comes round IAP (IAP turned off by
  mistake, a grant on the project that lets a caller to `run.app` directly) thus reaches nothing,
  and the key's touch is still asked on top. At a desk there is no IAP and no check.
- **The session.** A cookie, `__Host-operator`: `Secure`, `HttpOnly`, `SameSite=Strict`, `Path=/`,
  `Max-Age=600`; set by this host alone, sent by no other site's page, read by no script. The
  database keeps its SHA-256 and ends it ten minutes after it began, however it is used; sign-out
  ends it at once. Every request passes IAP first, so a session is no use without the Google
  identity IAP lets through. Every API route is a POST of the pages' group, held to the tool's own
  origin and the write header (`ApiRoutes`), and answers `no-store`.
- **Locks.** A step holds the operator's account before any row of its keys, sessions or
  enrolments, and `master-enrol` holds it before it removes keys or ends sessions, so the two take
  turns (`MasterDatabase.cs`). An enrolment or a sign-in spends its ceremony before that hold, as
  only the ceremony names the account; a key's approval or registration after it. Nothing else
  locks a ceremony, so the two orders do not wait on each other.
- **What only staging shows.** An enrolment and a sign-in through IAP in Chrome, Safari and
  Firefox with the owner's keys; the backup flag and the PIN as those keys report them; that IAP
  passes the `__Host-` cookie on to the service; what the page's request gets once IAP's own
  session has ended (a redirect to Google's sign-in, which the page, following no redirect, reads
  as no answer and asks for a reload); and whether the link's `#enrol=` fragment survives IAP's
  Google sign-in when the operator is not signed in to IAP yet (if it does not, open the tool's
  address first, then the link); that the assertion IAP signs for a request to the service has the
  audience `MasterIapAudience` says (the page names the form; staging shows it).
- **Built without a ruling of #433's** (agreed with the lead for slice 8):
  - *A hardware key, as far as the tool can tell.* A credential whose authenticator data says it is
    backup eligible is refused, at enrolment and for every further key; no attestation is asked
    for and there is no list of key models. That proves the authenticator said, signed with the
    new credential's own key, that the credential cannot be copied to another device. It does not
    prove the authenticator is a security key, nor which: an authenticator is trusted for its own
    flags, a platform authenticator that keeps its credential to itself (a laptop's, a phone's)
    passes, and software made to lie about the flag passes too. Attestation with a list of models
    would prove the model, at the cost of the list's upkeep and of the keys that send none.
  - *The hosts compiled in.* The origin, the relying-party ID and IAP's audience are in
    `Deployment.cs`, read there and nowhere else; if the owner rules otherwise, the deploy step
    tells the revision its own address and that one place reads it.
  - *The account's removal right.* `master_role` may update `removed_at` on `operator_account`
    and no other column (`MasterApiTests` holds it): a step holds the operator's account with
    `select ... for update`, and PostgreSQL grants a row lock only to a role with an update right on
    some column of the table. No statement writes it. A master service taken over could use it to
    mark an operator removed, which shuts that operator out (no step takes a removed account); it
    cannot let anyone in, since an account, its keys and its sessions are made only through
    `master-enrol` and the keys' ceremonies. Accepted by the lead for the lock.
  - *The connection limits.* The master tool's two take the sum to 22 against the 19 that are ours
    (the table of logins above): over on purpose, as ruling 82 allows.
- **What is deleted, and when.** Ceremonies and enrolments a day after they expired, sessions
  180 days after, by the job runner ("The job runner", #674); the operator's actions and their
  addresses likewise (part C below).

**The operator's actions** (slice 8, part C; #434 B9). With two keys, an operator asks the tool
for an action, reads the one sentence the service made of it, and approves it with a touch of a
key; the job `operator-action` does it, and the tool shows how it ended
(`cloud/Schema/migrations/0012_operator_actions.sql`, `cloud/Data/MasterDatabase.Actions.cs`,
`cloud/Master/MasterApi.Actions.cs`, `cloud/SignIn/OperatorActionCommand.cs`). The kinds are
five: make a team and mail its owner an invitation (as `make-team` does), put an account on the
support list, take someone off it (as `support-person` does, writing the operator's log an entry of
each break-glass the removal ends), and open a break-glass on a team for a person of the list, with
a reason and 1 to 72 hours, and end one (as `break-glass` does, mailing the team's owner and admins
and writing its entries; "The break-glass" above). The route holds a break-glass's reason and hours
to the command's rules (`BreakGlassReason`), and the team must be in the registry. The operator's
mark and restore of a team with no owner will be another kind, added by replacing the check of the
kinds.

- **Who may do what.**

  | Who | May | Held by |
  |---|---|---|
  | `master_role` | insert an action with what it is asked with (the columns of `Policies.ActionAsked`; never `asked_at`, which is 0012's default, the database's clock), and its address; update `approved_at` and `approved_with` alone; read the support list | column grants (`Policies.cs`) |
  | `signin_role` | update `execution`, `started_at`, `ended_at` and `outcome` alone; read an action and its address, and delete the address; read whether an operator and a key are live (`id`, `removed_at`, `operator_id`), nothing else of them | column grants |
  | the master tool's account (`master@…`) | start the job `operator-action`, and no other job: `roles/run.invoker` on that job alone (`master.tf`), which carries `run.jobs.run` and not `run.jobs.runWithOverrides`; the service is told the job's name (`OPERATOR_ACTION_JOB`) | OpenTofu; the staging test asserts the grant, on that job alone, and no Cloud Run role among the account's roles of the project |
  | the job `operator-action` | run under the sign-in service's account and login, with no arguments | `sign_in.tf` |
  | `system_role` (the job runner) | nothing on the actions; run `guard.operator_forget()`, which deletes an action's address a day after its approval or its touch's expiry, an action never approved 180 days after its touch expired, and any other 180 days after its latest time (#674) | the function's one grant (`Functions.cs`); `OperatorAgeTests` |

- **What the sentence is made of cannot change before the touch.** The tool renders it, when the
  action is asked for and again on the record, from the action's own row (kind, name, team, support
  person, hours, reason), its address row (the address and the owner's name), the support person's
  listed name and the team's name in the registry. `master_role` cannot update any of those
  columns, `signin_role` cannot update any of them either (it writes how an action ended, and
  deletes an address, never changes one), and nobody may update `support_person.name`
  (`OperatorActionTests` holds each) or a team's name. The approval re-reads the action under a
  row lock and asks that its address, the person and the team it names are still there. A
  break-glass's sentence says its whole reason, which is mailed; the record says what it was for
  without it.
- **A touch approves one action, once.** The assertion's challenge is the action's own, kept on its
  row, in the session of the operator's it was asked in (another session of the same operator's is
  refused); an answer made for one action is refused for any other, the same content included, and
  an approved action is not approved again. The action lasts five minutes from `asked_at`, which
  the database writes and the tool may not, by the database's clock. The action names its operator,
  its session and the key that approved it by bare ids, as it names a team and a person of the
  list: an operator account is never deleted, and the command does an action only for a key of the
  live operator it names (`SignInSql.TakeAction`).
- **What a held master service could make the job do.** A master service taken over holds
  `master_role`, which writes an action and its approval: it can approve an action with no touch.
  The touch holds against a stolen session or a Google identity IAP lets through, not against the
  service itself. What the service cannot do is give the job anything but rows: the job is started
  with no override and takes no arguments, takes only an action approved within the hour whose
  `approved_with` is, when it runs, a live key of a live operator, and does each by the kind's
  command, held to that command's rules. So a held service can have exactly the five kinds done,
  with any content those rules accept (a team made and its owner's invitation mailed to an address
  of its choosing, an account put on the support list, someone taken off it, a break-glass opened or
  ended), twenty an execution at most, and never another program, another step or free input.
  A break-glass is among them, with no touch: by make team (an invitation to an address of its
  choosing, so an account of its own) and support person add, a held service can put an account
  it holds on the support list and then let it into any active team with an owner, as a viewer,
  72 hours at a time and again after. Nothing in the tool or the job stops that; what holds is
  that it is seen: the team's owner and admins are mailed that it is open, until when and why (the
  day's count of mail holding how many such mails go), the members page shows it, the team's audit
  row says "by the operator", and the operator's log has an entry of each action and of each
  opening, which the service has no right to remove. The reason mailed to the team's owner and
  admins, team after team, is then text of its choosing sent from our own sender: a link and an
  address are refused (`BreakGlassReason`), a phone number or instructions to follow pass, as many
  times as the day's count of mail allows. And it can end any break-glass, stopping a real
  investigation; the log has the end, and the team sees it go. This is the widest of what #694
  describes.
- **At most once.** The command takes an action in a transaction of its own (oldest approval
  first, `for update skip locked`) and writes its start and the execution's name; the step runs in
  the command's own transaction, as it does by hand; the outcome is written in a third, and the
  address deleted with it. An execution that stops between leaves the action started with no
  outcome, shown as running, and never taken again: the job's log says how far it went; its
  address goes a day after its approval, by the job runner. This is
  not one transaction with the step, as the plan had it: the step's command keeps its own, as
  reviewed, and a team's owner is not mailed twice. Two executions at once take an action each.
- **The approval starts the job.** The tool asks Cloud Run's API (`POST …/jobs/operator-action:run`,
  the token its account's from the metadata server) and answers whether it started; one that did
  not start leaves the action approved and waiting, and the page offers to start the job again
  (`/api/actions/run`). Nothing in the tool waits for the job: the page reads the record every three
  seconds until the action has ended.
- **The record.** The operator's own latest fifty actions, with what each was for (the
  sentence's part with no address), how it stands and how it ended. No address is kept once an
  action has ended, nor shown before. Another operator's actions are not the tool's to read: the
  tool is held to its operator, as its statements are (`ServerAloneTests`); every operator's are in
  the operator's log.
- **The log.** The command is the one writer of the operator's log for these actions (#653's
  `OperatorLog`): an entry of each action it takes (`actions/<action>.json`, "The operator's log"
  above), written after the action is started and before its step, so that no step is done without
  one. An action whose entry the log does not take is ended failed and never done; with no log
  named, the job takes no action, and they wait for their hour. A break-glass's step writes its own
  entries besides. The master tool writes no log entry and has no right on the log's bucket.
- **Not yet: a touch that binds the master service itself** (#694). The tool writes the approval
  (`master_role` updates `approved_at` and `approved_with`), and it also makes keys (it inserts
  `operator_credential` and `operator_enrolment`, and `master-enrol` runs as its login). So a held
  master service can approve with no touch, and the job checking the stored assertion would not stop it:
  the service could enrol a key of its own first. It can have the five kinds done, with what their
  commands accept, a break-glass for an account of its own among them (above), seen by the team; it
  cannot have anything else done. It can also cancel an execution of
  `operator-action`: `roles/run.invoker` carries `run.executions.cancel` with `run.jobs.run`.
  Cancelled before it takes an action, the action waits for the next start within its hour;
  cancelled after, the action stays started with no outcome and is never taken again, so a
  cancel can stop an action, never repeat or change one. It cannot write when an action was
  asked, and so cannot stretch the five minutes it waits for its touch: that time is the
  database's own, and the approval counts the minutes from it. For the touch to bind it, `master-enrol` would
  run under a login of its own, a further key and every approval would be assertions verified by a
  verifier the service does not hold, which writes the key and the approval, and `master_role`
  would lose those rights: the issue lists the steps and their price.
- **Built without a ruling** (agreed with the lead for slice 8):
  - *An hour to start.* An approval not started within an hour is ended refused; a job that did not
    start is started again from the page within that hour.
  - *Five minutes to touch.* As a sign-in's ceremony lasts; counted by the database from the time
    it wrote as the action was asked (`asked_at`'s default). An action keeps no time it expires at.
  - *No action without its entry.* With no log named, or an entry the log does not take, no kind is
    done, make team and the support list included, which part C's first half did with the job's
    log alone: the action waits, or ends failed, and is never done unlogged.
  - *The entry of an action* (part C's second half): ids, the kind, the hours, the times and the
    execution, and the command's words where it refused the action at its taking, which has an
    entry too; never a name, a reason or an address.
  - *Entries of the master tool's own in the operator's log* (asked, approved): not built. The
    command's entry of each action it takes says when it was asked and approved; an action asked
    and never approved, or approved and never taken, has its row alone.
  - *The ages of the operator's records* (#674): an action's address a day after its approval or
    its touch's expiry; an action never approved 180 days after its touch expired, so that an ask
    made with no touch (the trace a held master session would leave) stays as long as the rest of
    the record, ruled by the lead; any other 180 days after its latest time, the audit log's age
    (#433, ruling 39); ceremonies and enrolments a
    day after they expired; sessions 180 days after, the audit log's age too. No ruling gives the
    operator's records a time.

## Where things are

```
cloud/                  the services, their tests, their image, the sites' pages
  Service/                what every service shares: how it starts, /health and /version
  Server/, SignIn/        the web server; the sign-in service
  Jobs/                   the job runner: what the service does on its own, by the hour
  Master/                 the master tool, behind IAP, with its own page
  web/, signin_web/       the main site's page; the sign-in host's
  firebase.json           each site's page and its rule, by the service it is in front of
  Snapshot/               the schema and the statements as committed text, which the tests hold
                          (`just cloud-snapshot` writes it)
  deploy/staging.yaml     a run in staging: the steps Cloud Build takes, in order
  deploy/production.yaml  a run in production
  deploy/steps/           one script per step
  deploy/github/          what the workflows on GitHub run: the gate, asking for a run, the issue,
                          and the gates on a pull request (no edit, additive)
  deploy/tests/           the steps and the issue script run against stand-ins for gcloud and gh,
                          and the gates on a pull request on planted ones
infra/
  modules/platform/       everything inside a project, in OpenTofu (sign_in.tf: what the switch holds)
  envs/staging/           staging's settings and state; tests/: what its plan holds
  envs/production/        production's settings and state; tests/: what its plan must not hold
  bootstrap/              run by hand: bootstrap.sh, the frame its trigger runs and the trigger's
                          one right; the spend cap;
                          turning a disabled site back on; the DNS records a name needs;
                          making a team; the mail key and its proof; who passes IAP to the
                          master tool; the Organization's policies
  spend_caps.json         each project's Cloud Run spend cap, which spend_cap.sh sets and checks
.github/workflows/
  build-cloud.yml               builds and tests; holds no identity in Google Cloud
  cloud-deploy-staging.yml      asks staging for a run, once master's workflows have passed
  cloud-deploy-production.yml   asks production for a run, when a release is published
```

## How a release runs

1. **GitHub Actions asks.** The deploy workflow signs in to Google Cloud with a short-lived token
   that Google accepts only from that workflow file, on master (staging) or on a release's version
   tag (production). No key is stored anywhere. The token carries two rights: to publish a message
   on the project's `deploy-requests` topic, and to read a build's state. The message names a
   commit; it can say nothing else.
2. **The frame vouches** (`bootstrap/frame.yaml`). The project's trigger runs it for each
   message. It reads this repository anonymously, checks that the commit is on master (and, in
   production, that it is the commit a version tag names), and starts that commit's own pipeline.
   Cloud Build has no connection to GitHub. Before it does anything with a message it holds
   each field to one fixed form (a commit id; a run key; no tag in staging, a version tag in
   production), and `bootstrap/frame_test.sh` runs that check against requests it must refuse.
3. **The pipeline runs** (`cloud/deploy/<environment>.yaml`), as the project's pipeline identity:
   - `fetch` the commit; `order`: stop, changing nothing, if a newer commit is already serving;
   - `infra`: `tofu apply`, then write down the services and sites the environment has, and its
     database if it has one, with what each service is told of it;
   - `image` (staging): build the image once, tagged by its commit, and push it;
     `resolve` (production): find the image staging ran for this commit, and stop if there is none;
   - `guard`, then `migrate`: the database before the services, each a Cloud Run job of this
     run's image ("The database", below). With no database each passes having done nothing;
   - `deploy` each service's revision with no traffic, from the one image, by its command,
     with the database's socket and the service's own login where there is a database;
     `check` that each one's `/version` answers this commit and its `/health` answers as that
     service (every service answers the same commit; the name tells a revision started by
     another's command) and, where it is told of a database, as signed in to it (a service behind
     IAP is asked through it, "The master tool"); only then move the
     `traffic` of each. One service failing its check
     leaves the traffic of all where it was;
   - `commands`: give each of the operator's commands (below) the run's image, so that a command
     run by hand is the code that serves. It runs none. With no commands it passes having done
     nothing;
   - `scheduled`: give each scheduled job (the job runner, below) the run's image, so that the
     next hour runs the code that serves, after this run's grants. It starts none. With none it
     passes having done nothing;
   - `hosting`: release every site in one release, and ask each for every page it has (each
     `*.html` at its address without `.html`, by its title, so a page Hosting passed on to the
     service fails the run) and for its own service behind it;
   - `settled`: a second `tofu plan` must find nothing to change;
   - `rehearse` (staging): this commit's `guard` and `migrate` once more, on an empty database
     made for them on the same instance through Cloud SQL's API and dropped after, whatever
     happened (`steps/rehearse.sh`; #645). It is what production's run that turns its switch on
     does, every file from `0001` in one go, where staging's own database grew a file at a time.
     The jobs are the run's own, told the other database for that execution alone. Roles belong
     to the instance, so making them from nothing is not rehearsed; schemas, who may connect, the
     files, the policy script and the catalog test are. A failure is the commit's: it is not
     marked, and the next commit that fixes it is. It adds a few minutes to a run. The database
     is the run's own, `rehearsal_<when the step began>_<the build's id>`, so runs that overlap
     never meet; before making it the step drops any other `rehearsal_` database made longer ago
     than staging's timeout, whose run is over, and any named plainly `rehearsal` (which no run
     makes now), and leaves the rest. One it could not drop, or
     could not list, is said so in the log and left for a later run;
   - `mark` (staging): the image gets the tag `staging-<commit>`, which is what production
     looks for. It is last, so only a commit whose whole run passed can be released.
4. **GitHub Actions reads the result**: the build's state and the step that failed, never its log.
   A failed run opens the issue "Cloud deploy failing: <environment>", assigned to the owner; a
   later failure is a comment on it; the next run that passes closes it.

The log of a run is in Cloud Logging, in the project:
`https://console.cloud.google.com/cloud-build/builds?project=<project>`.

## Made once by hand

What the pipeline cannot make for itself, since it runs inside it. Staging first, then production.
Each step needs the owner's go-ahead: a project is billable and its id can never be changed.

### 1. The projects and their pipelines

Signed in to Google Cloud as the owner (`gcloud auth login`):

```bash
infra/bootstrap/bootstrap.sh staging --organization ORG_ID --billing-account BILLING_ID
```

`ORG_ID` and `BILLING_ID` are read with `gcloud organizations list` and
`gcloud billing accounts list`. They are not secrets, and they are not written into this
repository either: pass them on the command line and do not commit what the script prints.

The script makes the project, turns on the first APIs, and makes the state bucket, the pipeline's
identity, GitHub's link, the topic, the trigger (with its one right, step 1b) and a budget alert (¥5,000 a month in staging,
of which the database is about ¥2,000; ¥3,000 in production), held to that amount at each run.
It ends by showing the Organization's policies in effect on the project (`bootstrap/policies.sh`,
which changes nothing and can be run alone, as the owner, before a release that asks the project
for something new). Each is limited, with its rules, or has no limit in effect, or could not be
read, which says nothing of whether it is set.
It can be run again at any time; it has to be run again after a change to `bootstrap/frame.yaml`
or to the script, and after a deploy workflow is renamed.

### 1a. The first run, started by hand

A run needs its commit on master, since the frame refuses any other. Until the workflows have
proved themselves, a run is started by hand, under the owner's login, by publishing the message a
workflow would publish:

```bash
gcloud pubsub topics publish deploy-requests --project inferno-racing-staging \
  --message '{"commit": "FULL_COMMIT_ID_ON_MASTER", "tag": "", "run": "1-1"}'
```

The two builds it starts (the frame, then the pipeline) are in the console's Cloud Build history.

Once such a run has passed, tell the repository the project's number, which switches the deploy
workflow on:

```bash
gh variable set CLOUD_STAGING_PROJECT_NUMBER --body NUMBER -R m3rlin45/motorsports_data_notebook
```

Without the variable a deploy workflow does nothing. Set it only after a run has passed: from
then on every merge is run, and a run that fails opens an issue. Production has no run by hand
before its first release (step 2a).

### 1b. The old Cloud Build account keeps one right

When Cloud Build's API is turned on, Google gives its old account,
`PROJECT_NUMBER@cloudbuild.gserviceaccount.com`, `roles/cloudbuild.builds.builder` on the whole
project: 78 rights, among them reading, writing and deleting the objects of every bucket
(the OpenTofu state's, the ledger's). Our builds do not run as it, the trigger naming the
pipeline's account, but the trigger starts each build as it: Google's pages say it "must retain the
cloudbuild.builds.create permission to initiate triggered builds", and with none no run starts.
The project's audit logs show nothing else done as it.

So the bootstrap gives it a custom role, `triggerStarts`, holding `cloudbuild.builds.create` and
nothing else, and only then takes the broad role away (`bootstrap/trigger_rights.sh`, which
`bootstrap.sh` runs after the trigger). For a project made before that, signed in as the owner:

```bash
infra/bootstrap/trigger_rights.sh make  staging
infra/bootstrap/trigger_rights.sh check staging
```

- `make` prints the command that gives the broad role back and the account's roles afterwards.
  Run again, it changes nothing. If the narrow role cannot be made or granted, or the project's
  policy does not show it held, the broad role is left in place; if anything cannot be read, it
  stops, saying what. It grants and takes away only without a condition: a grant under a
  condition is never taken for the role, and one already there is printed and left.
- `check` prints every role the account holds on the project, and fails, loudly, unless that is
  `triggerStarts` alone, granted without a condition, at stage GA (a disabled role grants
  nothing; no stage but GA is taken as usable), holding that one right alone. It is how
  production is read: only the owner's login may read production's policy.
- `check` reads the project's policy only: it does not see a grant to the account on a bucket,
  a service account, the folder or the Organization.
- The custom role is the bootstrap's, and OpenTofu neither declares nor adopts it: if an apply took
  the trigger's right away no run could start, and so none could put it back.
- Google gives the broad role when the API is turned on, and does not say whether it ever gives it
  again: `check` after a change to the project's APIs or to Cloud Build, and before production's
  switch.

To try it on staging (the owner's word first; not run by anyone else): at a time when no merge is
on its way, `make staging`, then `check staging`, then start a run by hand as in step 1a. The run
starts within minutes: its first build, the frame, appears in Cloud Build's history and the
pipeline's after it. A grant can take a few minutes to be honoured, so if the frame does not
appear, wait five minutes and publish again; if it still does not, give the broad role back with
the command `make` printed, and say so in #602.

### 2. After production's project exists

Staging's repository holds the images, and production reads them: `image_readers` in
`infra/envs/staging/main.tf` names production's Cloud Run service agent and its pipeline (the
bootstrap prints the first; both exist once production's bootstrap has run). That change has to
be merged and released in staging before production's first run, or production is refused the
image.

### 2a. Production's first release, and every release after

A run in production needs a version tag, since the frame refuses any other commit, so production
has no first run by hand: its first run is its first release. Before the first one, tell the
repository production's project number, or publishing the release does nothing in the cloud:

```bash
gh variable set CLOUD_PRODUCTION_PROJECT_NUMBER --body NUMBER -R m3rlin45/motorsports_data_notebook
```

Before publishing any release, check that staging has run the commit to be released. Production
builds nothing and takes staging's image for the commit. A commit has none, and its release stops
at `resolve`, when its staging run was skipped (one of its other workflows failed), when that run
failed at any step, or when the commit was never the tip of a push: of several commits merged
together only the last is run. Release the tip of a merge.

```bash
gcloud artifacts docker images describe \
  asia-northeast1-docker.pkg.dev/inferno-racing-staging/images/server:staging-FULL_COMMIT_ID
```

A release's tag cannot be moved (step 3). A run that failed for a reason that is not the commit's
(a new project's delays, an outage) is run again on the same release: re-run the workflow's run
on GitHub. A failure that needs a change to the code needs a new version.

A new project's first run does fail that way, once: production's (v1.4.1) was refused at `infra`
when it made the off switch's trigger, minutes after the identities it needs, and the same run
started again passed.

A run in production has an hour (`timeout` in `cloud/deploy/production.yaml`), staging's half
an hour. The run that turns production's switch on makes the database instance, 14 minutes on
staging, in the same apply as the rest of the switch. A build that runs out of time inside an
apply is stopped with it: the state's lock can stay held and what the apply was making can exist
outside the state, and no re-run puts that right (the next one waits two minutes for the lock and
fails); it takes `tofu force-unlock` and `tofu import` under the owner's login (#644). The deploy
workflow waits for a run as long as its file allows and ten minutes more (`cloud/deploy/github/run.sh`).

### 3. Release tags

The ruleset on master does not cover tags. A second ruleset makes `v*` tags immovable, so that a
release's tag keeps naming the commit that was released (#442 J5). Nobody is exempt; a tag is
made, as today, by whoever may publish a release.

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

The zone is at DNSimple and the owner makes each change (#449 A3).

- **Staging.** Add `staging.inferno.racing` to `hosting_domains` in `infra/envs/staging/main.tf`
  and merge. `infra/bootstrap/dns_records.sh staging` then lists the records Hosting asks for and
  the state of the name, site by site. The owner adds those and no others. Then check
  `curl -4 https://staging.inferno.racing/version` and the same with `-6`.
- **The sign-in host** (#434 B2; #433, ruling 61). Its names are `sign_in_domains`, on the second
  site: `auth.staging.inferno.racing` in staging, and `auth.inferno.racing` in production once its
  switch is on. The same script lists its records under the site `<project>-auth`. The name is the
  environment's relying-party ID: do not change one after a credential has been enrolled under it.
- **The apex**, once staging's name has gone through and production serves at its own address:
  the steps of #449 A3, with `inferno.racing` and `www.inferno.racing` (redirecting to the
  apex) added to `hosting_domains` in `infra/envs/production/main.tf`. The apex is a DNSimple
  ALIAS. It pointed at GitHub Pages, and the cutover (2026-12-08) was one edit of it, to
  `inferno-racing-prod.web.app`: the name was never without an answer, it gets Hosting's IPv4
  and IPv6 addresses as staging's CNAME does, and going back is the same edit. An ALIAS cannot
  share a name with A or AAAA records, so plain records would have meant deleting it first.
  With the ownership TXT and the `_acme-challenge` TXT records in place first, Hosting issued
  the certificates before the names pointed at it.
- **Mail's sending records** (#434, slice 5; "Mail"). For each sending domain Resend lists a TXT
  record with the signing key at `resend._domainkey` under the domain, and an MX and a TXT (SPF)
  record at `send` under it, which is where bounces go; none is at a name another record uses.
  The owner added the six for `staging.inferno.racing` and `inferno.racing` on 2026-12-12, and
  not the CNAME Resend lists beside them.

### 5. Spend limits

Three things bound what a bad day costs (#449 A5). The budget alert of step 1 tells and stops
nothing; the other two act.

**The Cloud Run spend cap**, a month's limit on each project's Cloud Run spend, after which new
requests are refused until the next month. It belongs to the billing account, so it is set under
the owner's login and not by the pipeline. The amounts are in `infra/spend_caps.json`:

```bash
infra/bootstrap/spend_cap.sh set   staging --billing-account BILLING_ID
infra/bootstrap/spend_cap.sh check staging --billing-account BILLING_ID
```

`check` fails when what is set differs from the file or the cap is not armed. A cap that has acted
and been lifted by hand does not act again that month unless its amount is raised, and the service
takes up to an hour to come back.

**The Hosting off switch**, declared in OpenTofu (`modules/platform/off_switch.tf`). When Hosting
has sent more than 10 GB in a day, an alert starts a workflow that disables the sites: they serve
nothing, and a flood on a page is an outage and not a bill. The services' own `run.app` addresses
are not affected. The sites stay off until the operator turns them back on, once the cause is known:

```bash
infra/bootstrap/hosting_on.sh staging
```

**One switch for every site of a project** (#434 B10). The alert sums the bytes of every site and
names none, so the workflow disables them all, whichever was flooded: a flood on the sign-in host
takes the main site down with it. The workflow tries every site and fails afterwards if one could
not be disabled. `hosting_on.sh` turns back on each site that is disabled.

A deploy does not turn them back on: while any site is disabled, a run fails at its `hosting`
step before releasing anything, and the issue it opens says so. To test the switch in staging,
lower `hosting_off_switch_bytes_per_day` for staging, merge, send that much, turn the sites
back on, and only then merge the limit's return (a run started while a site is off fails).

As tested in staging on 2026-12-09, over its two sites (the limit lowered to 20 MB; 14 MB sent
from the main site and 11 MB from the sign-in host's, so that neither passed the limit alone):

- **Both sites were off 14 minutes after the traffic**, by one run of the workflow, which
  answered with both sites' ids. The alert counts the project's sites together.
- Every name of both sites answered 404; both services' own addresses kept answering.
- `hosting_on.sh staging` turned each site back on, and run again found neither disabled.
- Not run for real: a deploy started while the sites are off. The `hosting` step's check of
  each site is covered by the stand-in tests, and for one site by the test below.

As tested in staging on 2026-12-08, when it had one site (the limit lowered to 20 MB, 28 MB sent
in 22 s):

- **The site was off 16.5 minutes after the traffic.** 14.5 of them were Hosting's metric
  arriving (in batches, some 7 and 14 minutes late), 2 the alert and the workflow. The limit is
  therefore passed by whatever a flood sends in a quarter of an hour.
- Both names of the site answered 404; the service's own address kept answering. A run started
  meanwhile failed at `hosting` and opened the issue, and the next run that passed closed it.
- **The switch acts once, and is then unarmed for up to a day.** The alert reports when it opens
  and not again while it stays open, and it stays open for as long as the last day's bytes are
  over the limit. With the site turned back on, the same traffic sent again was not stopped. So
  turn a site back on only once the traffic has gone, and know that nothing stops a second flood
  until the day's sum has fallen back under the limit. Arming it again sooner is not built.

### 6. The owner's mail when the job runner stops

Two alerts of Cloud Monitoring watch the job runner's finished executions
(`run.googleapis.com/job/completed_execution_count`, by result), declared in OpenTofu behind the
switch (`modules/platform/runner_alert.tf`):

- **"The job runner failed"** opens at the first failed execution, and mails then. Failures every
  hour keep it open, as one incident; it closes two to three hours after the last failure (its
  two-hour count is 0 again, or its series has stopped for half an hour, `auto_close`), and a
  failure after that mails again.
- **"The job runner has not run"** opens when no execution has finished, succeeded or failed, for
  three and a half hours: the scheduler stopped or paused, or its start refused. The job
  starts at seven past every hour, so that is three starts in a row with nothing finished, and a
  half hour for the run and the metric's delay; a deploy, or one start lost, mails nobody. A job
  that keeps failing keeps finishing, so it mails by the first alert alone. It closes at the next
  finished execution.

Each mails when its incident opens and not again while it stays open, nor when it closes. The mail
comes from `alerting-noreply@google.com`; its subject is the environment and the alert's name
("staging: the job runner failed"), and its text says what happened, the command that lists the
job's executions (and, for the second, the scheduler's), and what closes it. An execution's log is
at the address `gcloud run jobs executions describe EXECUTION --region=asia-northeast1` gives.

**What the absence alert cannot see.** Monitoring judges absence only on a series that has written
a point since the alert was made or last changed: an apply that changes it, or the script below
adding the channel, starts that again. A job that has not finished once since then never opens it:
one whose every start has been refused from the first apply, for instance. Nor does a job that has
been deleted: Monitoring leaves out the series of a deleted resource. `check` below says when the
job last finished, and fails when it never has, or not within the three and a half hours, or when
the job is not there.

**The owner's address is in no file, plan, state, log or test of this repository**, which is
public. OpenTofu declares both alerts with no channel and ignores their channels, so an apply
passes while there is none and never takes the owner's away; it does not read the channel either,
since a data source would copy its address into the state. Signed in as the owner, once an apply
has made the alerts:

```bash
infra/bootstrap/owner_alerts.sh make   staging     # asks for the address
infra/bootstrap/owner_alerts.sh check  staging
infra/bootstrap/owner_alerts.sh remove staging     # takes the address out of Google Cloud
```

- `make` asks for the address, sends it to Google in a file only the user can read (never on a
  command line) and prints it nowhere. It makes an email channel, "The owner", labelled
  `mails=owner`, and adds it to each alert that lacks it, keeping any other channel an alert has.
  Run again, with the same address or another, it puts the address in that channel and makes no
  second one. An email channel needs no verification: Google sends nothing to confirm the address
  and there is nothing to click, so the first mail the owner sees is an alert. An address that is
  a group's must let the group take mail from `alerting-noreply@google.com`.
- `check` fails, loudly, when an alert is missing, carries no channel or lacks the owner's, when
  the channel is turned off or unverified, and when the job has not finished as above.
  Whoever may edit Monitoring in the project can change where the alerts mail, and `check` does
  not see it: it never reads the address.
- `remove` deletes the channel, which takes it off both alerts; `check` then fails until `make`
  is run again.
- A change to an alert that OpenTofu must make by replacing it (a new alert, too) leaves it with no
  channel: run `make` and `check` after any apply that changes `runner_alert.tf`.
- Production has no job runner while its switch is off: `make production` stops before asking for
  anything, and `check production` fails.

**What it costs**, from Google's page as read on 2026-12-17
(`https://cloud.google.com/stackdriver/pricing`): nothing before September 2027, when alerting
starts to be charged ("Starting no sooner than September 1, 2027"). From then, $0.35 a month for
each metric reference in an alert's condition (one each here, $0.70 a month an environment), and
$0.50 a million points returned by the conditions' queries, run every 30 seconds: at one point a
query, some 173,000 points a month for the two, about $0.09. The page charges nothing for a mail.

**To try it on staging** (the owner's word first; nothing here is run by anyone else). It mails
the owner twice, and changes nothing but the scheduler's pause, which step 4 undoes:

1. `make staging`, then wait for the next hourly execution to finish, and run `check staging`: it
   passes and names that finish.
2. The failure:
   `gcloud run jobs execute jobs --region=asia-northeast1 --args=jobs/InfernoCloud.Jobs.dll,try-the-alert`.
   The job runner refuses any command but `run` (with `--purge-up-to=N` at most) and ends with code 2 before opening the database,
   so the execution fails and touches nothing. The first mail comes within minutes.
3. The same command again, within the hour: no second mail, the incident being open still. The
   alert closes two to three hours after that second failure.
4. The absence, once the failure alert has closed:
   `gcloud scheduler jobs pause jobs-hourly --location=asia-northeast1`. The second mail comes some
   three and a half hours after the last finished execution. Then
   `gcloud scheduler jobs resume jobs-hourly --location=asia-northeast1`: an apply does not resume
   it (`jobs.tf` leaves `paused` to the job), and the sweep waits meanwhile. The alert closes
   after the next hour's execution, and `check staging` passes again.

## Rules for changes

- **Nothing here holds a secret.** No key, token or password is in the repository, in the state or
  in a script, and no service-account key is ever created. State and variable files are ignored by
  the repository (`.gitignore`). The system stores one secret, the mail key, and it is in Secret
  Manager alone: OpenTofu declares its container and never a version ("Mail").
- **No person's address is declared.** A channel that mails a person is made by hand and OpenTofu
  ignores an alert's channels ("Made once by hand", step 6); nothing reads a channel, since a data
  source would copy its address into the state.
- **OpenTofu declares everything inside a project except what the bootstrap made**, and never
  adopts those. Every access rule in `modules/platform` is one member of one role: a rule that owns
  a whole policy would remove the pipeline's own role.
- **OpenTofu ignores a service's image, command and traffic**, which the deploy steps set, so that
  an apply does not undo a deploy or a rollback. A new service is declared with Google's sample
  container and no command; the first run that has it deploys the image and its command together.
- **What a revision is told, the deploy step sets.** A deploy names its revision, and Cloud Run
  refuses a change to a service that carries that name with other settings (409, "Revision named
  … with different configuration already exists"; found in staging on 2026-12-10). So once a
  service has been deployed, an apply cannot change anything its revisions carry: an environment
  variable, a socket, a limit. The database's settings and its socket therefore reach a service
  through the module's `settings` output and the `deploy` step, and OpenTofu ignores them on the
  service. A job has no revisions and takes them from OpenTofu.
- **A change to the database is a numbered file or a rule, never a hand.** A table is a new file
  in `cloud/Schema/migrations/` (`0007_what_it_adds.sql`: tables and nothing else, every name with
  its schema), and a released file is never edited: the database keeps each file's hash and
  `migrate` refuses a changed one. A new file, or a changed statement, is committed with the
  snapshot it moves (`just cloud-snapshot`). On a table the last release has, a new constraint
  passes the additive gate only with its line ("The additive gate" above). A role, a membership or
  a login's limit is a rule in `cloud/Schema/Roles.cs`. A new login is its service account in
  `database.tf`'s list, and its name given to the `guard` job and to the roles script.
- **A new service or site is three things in one commit**: its resource behind the switch with
  its place in the module's `services` or `sites` output; its command in `command_of` and its
  folder in `cloud/Dockerfile`; for a site, its entry in `cloud/firebase.json`, named by the
  service. A second plan must stay clean: reuse the shapes that are there.
- **The pipeline applies with no approval step.** A change to `infra/` is applied to staging when
  it is merged and to production when a release is published.
- **The frame is the one part of a run that is not the commit's own.** Keep it to vouching and
  handing over; what a run does belongs in `cloud/deploy/`.
- **A build's log never leaves the project.** Nothing may copy it to GitHub Actions or to an
  issue: the repository is public, and a plan names every account and bucket.

## Checks without Google Cloud

The throwaway PostgreSQL listens on `127.0.0.1:54518` by default. To run cloud checks in another
worktree at the same time, choose an unused port, for example `INFERNO_TEST_POSTGRES_PORT=54519 just cloud-test`.

```bash
just cloud-test          # the services' tests
just cloud-snapshot      # writes the snapshot of the schema and the statements afresh
                         # (cloud/Snapshot), which the tests hold
just cloud-infra-check   # OpenTofu's formatting and validity, what each environment's plan holds
                         # (production's switch), the shell scripts, and the tests of the frame,
                         # the steps, the issue script and the gates on a pull request
```
