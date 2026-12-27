# Replay from a surviving database

Fence the source and restore target before running the tool. Use an isolated copy
of the surviving database for a rehearsal while staging stays online. Keep
application routes and background jobs away from both copies.

Verify that the target was restored from the same source, after migration
`0019_security_ledger` installed capture and within the previous 42 days. The
backup or PITR record supplies the restore time. The two database connections
alone cannot establish that time.

Supply `INFERNO_RECOVERY_SOURCE_DATABASE` and `INFERNO_RECOVERY_TARGET_DATABASE`
privately with the isolated database connections and logins that can assume
`migrator`. Run `dotnet run --project cloud/Recovery -- replay` from the
repository root. The source is read-only. The target must carry the same ledger
installation and every operation already there within the retention window
must match the source. A refused run leaves the target transaction rolled back.

After replay, keep the target isolated until fresh authorized sign-ins and
team boundaries pass validation. Every restored sign-in ends, an uploader's
too, and people link their uploaders again.
