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
team boundaries pass validation. All restored uploader grants are revoked.
Owners must approve their uploaders again.

# The uploaded files after a restore

The database comes back as it was at the restore point. The originals come from the vault's copy, which is
newer and holds no purged file. After replay, and before the service or the hourly job runs:

1. Pause the hourly job. In the vault, take away the transfer agent's right to write, or the copy removes there
   what the source lost. If it already has, restore those files from the vault's soft delete first (14 days).
2. Copy the vault's bucket to the new raw bucket: `gcloud storage rsync -r gs://VAULT/t gs://RAW/t`.
   Cloud Storage checks each file's checksum as it copies.
3. List what arrived, with each file's SHA-256 compared with its name: `cloud/Recovery/list.sh RAW > LISTING`.
4. See what would change: `dotnet run --project cloud/Recovery -- originals < LISTING`, with
   `INFERNO_RECOVERY_TARGET_DATABASE` set as above. Then the same with `originals apply`.
5. Start the worker and the hourly job, which queues 200 files an hour. Recordings that survived in `samples` and
   BigQuery are written over, and those no file has any more go with the worker's daily comparison.
6. Give the agent its right back, once the raw bucket is complete.

A file without an original counts as purged: its row goes, and its uploader does not send it again by itself. An
original without a file was uploaded after the restore point: its team's owner gets it as `recovered-….xrk`. A
recording imported again keeps its id. Running the command again changes nothing.

What cannot come back: files uploaded in the last hour or so before the loss, and names and uploaders of files
newer than the restore point. A file deleted after the restore point is visible again and has to be deleted
again. A file purged in the last two hours before the loss can come back.
