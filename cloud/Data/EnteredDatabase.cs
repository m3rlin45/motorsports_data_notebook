namespace InfernoCloud.Data;

// Only the guard can resolve which team this request can commit. The job runner can
// repair a team but cannot submit facts, keys, SQL or a version number.
public sealed partial class TeamDatabase
{
    internal static Task<string> EnteredAsync(Transaction transaction, string operation) =>
        transaction.WayInAsync<string>("select guard.entered_commit(@Operation)", new { Operation = operation });
}

public sealed partial class SystemDatabase
{
    public Task<Guid[]> EnteredTeamsAsync(CancellationToken cancel) =>
        database.InTransactionAsync(Role, tx => tx.WayInAsync<Guid[]>("select guard.entered_teams()", null), cancel);

    public Task<string> EnteredRowsAsync(Guid team, CancellationToken cancel) =>
        database.InTransactionAsync(Role, tx => tx.WayInAsync<string>("select guard.entered_verify(@Team)", new { Team = team }), cancel);
}
