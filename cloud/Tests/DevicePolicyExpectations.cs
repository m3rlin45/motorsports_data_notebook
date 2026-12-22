namespace InfernoCloud.Tests;

internal static class DevicePolicyExpectations
{
    internal const string GuardUsage = "each role that works in a schema of guard_owner's may use it: grant usage on schema guard to device_role";
    private const string Execute = "each role runs the functions of guard_owner's that name it: grant execute on function guard.";
    private const string Transfer = "OUT team_id uuid, OUT id uuid, OUT status text, OUT size bigint, OUT sha256 text, OUT session_url text";

    internal static readonly string[] EntryGrants =
    [
        Execute + "device_contact(hash bytea, OUT id uuid, OUT team_id uuid, OUT team_name text) to device_role",
        Execute + "device_reserve(hash bytea, which uuid, new_id uuid, digest text, bytes bigint, file_name text, modified bigint, quota bigint, " + Transfer + ") to device_role",
        Execute + "device_lookup(hash bytea, which uuid, upload uuid, " + Transfer + ") to device_role",
        Execute + "device_attach(hash bytea, which uuid, upload uuid, url text, " + Transfer + ") to device_role",
        Execute + "device_store(hash bytea, which uuid, upload uuid, " + Transfer + ") to device_role",
        Execute + "device_close(hash bytea, which uuid, upload uuid, " + Transfer + ") to device_role",
        Execute + "device_cancel_candidates() to system_role",
        Execute + "device_cancel_done(which_team uuid, which_upload uuid, url text) to system_role",
    ];
}
