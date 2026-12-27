namespace InfernoCloud.Tests;

internal static class DevicePolicyExpectations
{
    internal const string GuardUsage = "each role that works in a schema of guard_owner's may use it: grant usage on schema guard to device_role";
    internal const string WorkerUsage = "each role that works in a schema of guard_owner's may use it: grant usage on schema guard to worker_role";
    private const string Execute = "each role runs the functions of guard_owner's that name it: grant execute on function guard.";

    internal static readonly string[] EntryGrants =
    [
        Execute + "device_cancel_candidates() to system_role",
        Execute + "device_reconcile(which_team uuid, which_upload uuid, url text, deadline timestamp with time zone) to system_role",
        Execute + "raw_forget() to migrator",
        Execute + "raw_purge_due() to system_role",
        Execute + "raw_removable(which_team uuid, digest text, aged boolean) to system_role",
        Execute + "raw_object_cursor() to system_role",
        Execute + "raw_save_page(token text) to system_role",
        Execute + "raw_save_position(which_team uuid, which_file uuid) to system_role",
        Execute + "raw_stored_batch(maximum integer, OUT team_ids uuid[], OUT ids uuid[], OUT hashes text[]) to system_role",
        Execute + "raw_still_stored(which_team uuid, which_file uuid, digest text) to system_role",
        Execute + "race_purge_due() to system_role",
        Execute + "import_start(which_team uuid, which_file uuid, OUT status text, OUT sha256 text, OUT size bigint) to worker_role",
        Execute + "import_parsed(which_team uuid, which_file uuid, parsed jsonb) to worker_role",
        Execute + "import_end(which_team uuid, which_file uuid, outcome text, why text) to worker_role",
        Execute + "import_troubled(maximum integer, OUT team_ids uuid[], OUT ids uuid[]) to system_role",
        Execute + "recording_leaving(which_team uuid, maximum integer) to worker_role",
        Execute + "recording_removable(which_team uuid, which_recording uuid) to worker_role",
        Execute + "recording_removed(which_team uuid, which_recording uuid) to worker_role",
        Execute + "recording_stored(which_team uuid) to worker_role",
        Execute + "recording_missing(which_team uuid, which_recording uuid) to worker_role",
        Execute + "recording_teams_due(part integer) to system_role",
        Execute + "import_overdue(maximum integer, OUT team_ids uuid[], OUT ids uuid[]) to system_role",
        Execute + "entered_commit(operation text) to team_role",
        Execute + "entered_teams() to system_role",
        Execute + "entered_verify(tenant uuid) to system_role",
    ];
}
