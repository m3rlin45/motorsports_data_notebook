namespace InfernoCloud.Data;

/// <summary>
/// The job runner's way to the main database (#434 B8): its role, and the work it does there. A
/// run is several pieces of work, each its own transactions; one that fails or gives up is told
/// and the next still runs, and what one leaves undone the next run finishes.
/// </summary>
/// <param name="database">The main database, signed in to as the job runner's login.</param>
public sealed class SystemDatabase(MainDatabase database)
{
    /// <summary>The role the job runner's login takes in every transaction (Schema/Roles.cs).</summary>
    internal const string Role = "system_role";

    /// <summary>
    /// The most statements of one kind a run sends, each deleting at most one row in a transaction
    /// of its own (<see cref="SystemSql"/>): this bounds a run's time; what is left the next run
    /// takes, and the run says so.
    /// </summary>
    public const int MostOfAKind = 5000;

    /// <summary>
    /// The longest a statement of the sweep waits for a row another transaction holds before the
    /// kind gives up, well under the database's wait before it looks for a deadlock (one second,
    /// PostgreSQL's default; the instance's flags leave it so, database.tf). The sweep holds a row
    /// only inside the one statement that deletes it (a recovery, and then its ceremonies by the
    /// cascade), so whatever comes to wait on it began waiting after the sweep did, and the sweep
    /// gives up first: in a deadlock with a step of a person's it is the sweep that ends, never
    /// the step.
    /// </summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// The sweep of the account tables: what has expired or been used and is past its age, of
    /// every account, deleted kind by kind (<see cref="SystemSql"/>).
    /// </summary>
    /// <param name="cancel">Stops the sweep between two rows.</param>
    /// <returns>Each kind, in the order swept: how many rows went, and how the kind ended.</returns>
    public async Task<IReadOnlyList<Swept>> SweepAsync(CancellationToken cancel)
    {
        var swept = new List<Swept>();
        swept.Add(await SweepAsync("ceremonies", SystemSql.SweepCeremony, cancel));
        swept.Add(await SweepAsync("passes", SystemSql.SweepPass, cancel));
        swept.Add(await SweepAsync("codes", SystemSql.SweepCode, cancel));
        swept.Add(await SweepAsync("recoveries", SystemSql.SweepRecovery, cancel));
        swept.Add(await SweepAsync("changes of address", SystemSql.SweepAddressChange, cancel));
        swept.Add(await SweepAsync("sign-ins of a team that is gone", SystemSql.SweepSignInOfGoneTeam, cancel));
        swept.Add(await SweepAsync("uses of a sign-in that is gone", SystemSql.SweepSignInUse, cancel));
        return swept;
    }

    /// <summary>
    /// One kind: a statement a transaction until one finds nothing due. A statement that picked a
    /// row and deleted none found it gone, or no longer due, once the transaction it waited for let
    /// it go; the kind goes on, and only a statement that picks nothing says that none is left.
    /// </summary>
    private async Task<Swept> SweepAsync(string kind, Statement<None, SweptRow> statement, CancellationToken cancel)
    {
        var rows = 0;
        try
        {
            for (var sent = 0; sent < MostOfAKind; sent++)
            {
                var one = await database.InTransactionAsync(
                    Role,
                    async transaction =>
                    {
                        await transaction.WaitAtMostAsync(LongestWait);
                        return await transaction.ReadOneAsync(statement, None.Value);
                    },
                    cancel
                );
                if (one.Picked is null)
                {
                    return new Swept(kind, rows, SweepEnd.NoneLeft, null);
                }

                if (one.Gone is not null)
                {
                    rows++;
                }
            }

            return new Swept(kind, rows, SweepEnd.Most, null);
        }
        catch (DatabaseException waited) when (waited.SqlState is LockNotAvailable or DeadlockDetected)
        {
            return new Swept(kind, rows, SweepEnd.GaveUp, waited.Message);
        }
        catch (DatabaseException failed)
        {
            return new Swept(kind, rows, SweepEnd.Failed, failed.Message);
        }
    }

    /// <summary>
    /// The most teams whose 14 days are over that an hourly run claims. More than this due at once
    /// is not what owners deleting their teams look like, so the run claims none, and fails, for a
    /// person to look (#434 B8: a tripwire). A run started by hand with a higher figure lets them
    /// through (Jobs/Program.cs).
    /// </summary>
    public const int MostPurged = 5;

    /// <summary>
    /// Where a test stops the purge or breaks it (<see cref="PurgePoint"/>), for the team named; never
    /// set but by a test.
    /// </summary>
    internal Func<PurgePoint, Guid, Task>? At { get; init; }

    /// <summary>
    /// The purge of every team whose 14 days are over (#434 B8; #433, rulings 107 and 108), a team at
    /// a time, each in three steps that can each be run again:
    /// <list type="number">
    /// <item>the claim (<see cref="SystemSql.ClaimTeam"/>), in a transaction of its own: the registry's
    /// row held, read again, and moved from deleted to purging where it is still deleted and due. A
    /// restore or purge now under way is waited for, or waits; one after it is refused. From here on
    /// nothing restores the team;</item>
    /// <item>the ledger's entry (<see cref="LedgerEntry.TeamPurged"/>), between the two transactions,
    /// written once: an entry there already was written by an earlier run of the same claim;</item>
    /// <item>the deletion, in a transaction of its own: the registry's row held and still purging,
    /// the account rows that name the team, the team's anchor row with every team row under it, the
    /// event of the account that marked it, and the registry's row last.</item>
    /// </list>
    /// A team a run claimed and did not finish (purging) is done first, from the entry, whatever
    /// the tripwire says: nothing restores it. A team given up on (a row held past
    /// <see cref="LongestWait"/>), or whose step failed, is left to the next run, and the next team is
    /// still done. The run's log counts teams and names none.
    /// </summary>
    /// <param name="ledger">The ledger; null where the environment names none, and then nothing is claimed or deleted.</param>
    /// <param name="most">The most teams due that the run claims; more than that, and it claims none (<see cref="MostPurged"/>).</param>
    /// <param name="execution">The job's execution, written in each entry, where it runs as one.</param>
    /// <param name="cancel">Stops the purge between two steps.</param>
    public async Task<Purged> PurgeAsync(ILedger? ledger, int most, string? execution, CancellationToken cancel)
    {
        if (ledger is null)
        {
            return new Purged(0, 0, 0, 0, 0, PurgeEnd.Failed, $"no ledger: the environment names no bucket for it ({StorageLedger.Variable}), so no team is taken");
        }

        IReadOnlyList<DueTeam> due;
        try
        {
            due = await database.InTransactionAsync(Role, transaction => transaction.ReadAsync(SystemSql.DueTeams, None.Value), cancel);
        }
        catch (DatabaseException unread)
        {
            return new Purged(0, 0, 0, 0, 0, PurgeEnd.Failed, unread.Message);
        }

        var claimed = due.Where(team => team.Status == "purging").ToList();
        var waiting = due.Where(team => team.Status == "deleted").ToList();
        var tripped = waiting.Count > most;
        var (purged, kept, gaveUp, failed) = (0, 0, 0, 0);
        string? firstGaveUp = null, firstFailed = null;
        foreach (var team in tripped ? claimed : [.. claimed, .. waiting])
        {
            try
            {
                if (await (team.Status == "deleted" ? ClaimAsync(team.Id, cancel) : MarkOfAsync(team.Id, cancel)) is not { } mark)
                {
                    // Restored, or brought back from its purge by a recovery, or finished by another run.
                    kept++;
                    continue;
                }

                await Stop(PurgePoint.Claimed, team.Id);
                var (name, entry) = LedgerEntry.TeamPurged(team.Id, mark.DeletedAt!.Value, mark.PurgeAfter!.Value, mark.DeletedBy, DateTimeOffset.UtcNow, execution);
                await ledger.WriteAsync(name, entry, cancel);
                await Stop(PurgePoint.Recorded, team.Id);
                if (await DeleteAsync(team.Id, cancel))
                {
                    purged++;
                }
                else
                {
                    kept++;
                }
            }
            catch (DatabaseException waited) when (waited.SqlState is LockNotAvailable or DeadlockDetected)
            {
                gaveUp++;
                firstGaveUp ??= waited.Message;
            }
            catch (DatabaseException refused)
            {
                failed++;
                firstFailed ??= refused.Message;
            }
            catch (LedgerFailed unwritten)
            {
                failed++;
                firstFailed ??= $"the ledger's entry: {unwritten.Message}";
            }
        }

        if (tripped)
        {
            return new Purged(
                purged,
                kept,
                gaveUp,
                failed,
                waiting.Count,
                PurgeEnd.Failed,
                $"{waiting.Count} teams are due, more than the {most} a run takes: none was taken, for a person to look (run --purge-up-to=N)"
            );
        }

        return failed > 0
            ? new Purged(purged, kept, gaveUp, failed, 0, PurgeEnd.Failed, firstFailed)
            : new Purged(purged, kept, gaveUp, failed, 0, gaveUp > 0 ? PurgeEnd.GaveUp : PurgeEnd.Done, firstGaveUp);
    }

    /// <summary>
    /// The claim: the team's registry row held and read again; moved to purging where it is still
    /// deleted and due, and its mark answered; or, where another run claimed it meanwhile, its mark
    /// answered as it is. Null where it is gone, restored, or not due by the transaction's clock.
    /// </summary>
    private Task<HeldMark?> ClaimAsync(Guid team, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                await transaction.WaitAtMostAsync(LongestWait);
                var held = await transaction.ReadOptionalAsync(SystemSql.HoldMark, None.Value, team);
                if (held is { Status: "purging" })
                {
                    return held;
                }

                if (held is not { Status: "deleted", IsDue: true })
                {
                    return null;
                }

                if (await transaction.RunAsync(SystemSql.ClaimTeam, None.Value, team) != 1)
                {
                    throw new DatabaseException("the team held for its claim did not move");
                }

                await Stop(PurgePoint.Claiming, team);
                return held;
            },
            cancel
        );

    /// <summary>The mark of a team a run claimed, read; null where it is no longer purging (finished by another run).</summary>
    private Task<HeldMark?> MarkOfAsync(Guid team, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                await transaction.WaitAtMostAsync(LongestWait);
                return await transaction.ReadOptionalAsync(SystemSql.HoldMark, None.Value, team) is { Status: "purging" } held ? held : null;
            },
            cancel
        );

    /// <summary>
    /// The deletion of a team claimed, whose entry is in the ledger: false where its registry row is
    /// gone already (another run finished it). The anchor row goes before the registry's, in the one
    /// transaction, so that no anchor is ever left without its registry row.
    /// </summary>
    private Task<bool> DeleteAsync(Guid team, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                await transaction.WaitAtMostAsync(LongestWait);
                var held = await transaction.ReadOptionalAsync(SystemSql.HoldMark, None.Value, team);
                if (held is null)
                {
                    return false;
                }

                if (held.Status != "purging")
                {
                    throw new DatabaseException($"a team claimed for its purge is {held.Status}");
                }

                await transaction.RunAsync(SystemSql.PurgeSignInUses, None.Value, team);
                await transaction.RunAsync(SystemSql.PurgeSignIns, None.Value, team);
                await transaction.RunAsync(SystemSql.PurgePasses, None.Value, team);
                await transaction.RunAsync(SystemSql.PurgeCodes, None.Value, team);
                await transaction.RunAsync(SystemSql.PurgeCeremonies, None.Value, team);
                if (await transaction.RunAsync(SystemSql.PurgeAnchor, None.Value, team) != 1)
                {
                    throw new DatabaseException("the team's anchor row was not there to delete");
                }

                await Stop(PurgePoint.AnchorGone, team);
                await transaction.RunAsync(SystemSql.RecordTeamPurged, new RowId(Guid.CreateVersion7()), team);
                if (await transaction.RunAsync(SystemSql.PurgeRegistryRow, None.Value, team) != 1)
                {
                    throw new DatabaseException("the team's registry row was not there to delete");
                }

                return true;
            },
            cancel
        );

    /// <summary>A test's stop or break at <paramref name="point"/>, where one is set.</summary>
    private Task Stop(PurgePoint point, Guid team) => At is null ? Task.CompletedTask : At(point, team);

    /// <summary>A statement waited past <see cref="LongestWait"/> for a row another transaction held.</summary>
    private const string LockNotAvailable = "55P03";

    /// <summary>The database ended the statement to end a deadlock.</summary>
    private const string DeadlockDetected = "40P01";
}

/// <summary>How a kind of the sweep ended in a run.</summary>
public enum SweepEnd
{
    /// <summary>A statement found nothing of the kind due.</summary>
    NoneLeft,

    /// <summary>The run sent the most statements of a kind it sends (<see cref="SystemDatabase.MostOfAKind"/>); the next run goes on.</summary>
    Most,

    /// <summary>
    /// A statement waited for a row another transaction held, and gave up (or the database ended it
    /// to end a deadlock): the kind is left to the next run. Not a failure of the run.
    /// </summary>
    GaveUp,

    /// <summary>The database refused a statement, or could not be reached: the run fails.</summary>
    Failed,
}

/// <summary>One kind of row the sweep deletes, as a run left it.</summary>
/// <param name="Kind">What the rows are, in words for the run's log.</param>
/// <param name="Rows">How many went.</param>
/// <param name="End">How the kind ended.</param>
/// <param name="Why">Why it gave up or failed, as the data layer says it (<see cref="DatabaseException"/>); null where it did neither.</param>
public sealed record Swept(string Kind, int Rows, SweepEnd End, string? Why)
{
    /// <summary>The kind as a line of the run's log.</summary>
    public override string ToString() =>
        End switch
        {
            SweepEnd.NoneLeft => $"{Kind}: {Rows} deleted, none left",
            SweepEnd.Most => $"{Kind}: {Rows} deleted, the most a run tries; the next run goes on",
            SweepEnd.GaveUp => $"{Kind}: {Rows} deleted, then gave up on a row another transaction held ({Why}); the next run goes on",
            _ => $"{Kind}: {Rows} deleted, then failed: {Why}",
        };
}

/// <summary>Where a test may stop the purge, or break it (<see cref="SystemDatabase.At"/>).</summary>
internal enum PurgePoint
{
    /// <summary>The claim's transaction, the row moved and not yet committed.</summary>
    Claiming,

    /// <summary>The claim committed (or found made by an earlier run), the ledger's entry not yet written.</summary>
    Claimed,

    /// <summary>The entry written (or found there), the deletion not yet begun.</summary>
    Recorded,

    /// <summary>The deletion's transaction, the anchor row and the account rows gone, the registry's row not yet.</summary>
    AnchorGone,
}

/// <summary>How the purge ended in a run.</summary>
public enum PurgeEnd
{
    /// <summary>Every team due was purged, or found kept.</summary>
    Done,

    /// <summary>A team's row was held past the longest wait (or the database ended a deadlock): left to the next run. Not a failure of the run.</summary>
    GaveUp,

    /// <summary>A team's step failed, the ledger could not be written, more teams were due than a run takes, or the registry could not be read: the run fails.</summary>
    Failed,
}

/// <summary>The purge as a run left it: teams counted by how they ended, and none named.</summary>
/// <param name="Teams">Teams purged.</param>
/// <param name="Kept">Teams found restored, not due or finished by another run, once held.</param>
/// <param name="GaveUp">Teams given up on, left to the next run.</param>
/// <param name="Failed">Teams whose step failed, left to the next run.</param>
/// <param name="Held">Teams due and not taken, more being due than a run takes.</param>
/// <param name="End">How the purge ended.</param>
/// <param name="Why">Why it gave up or failed, as the data layer or the ledger says it; null where it did neither.</param>
public sealed record Purged(int Teams, int Kept, int GaveUp, int Failed, int Held, PurgeEnd End, string? Why)
{
    /// <summary>The purge as a line of the run's log.</summary>
    public override string ToString() =>
        $"teams: {Teams} purged, {Kept} found kept, {GaveUp} given up, {Failed} failed"
        + (Held > 0 ? $", {Held} not taken" : "")
        + End switch
        {
            PurgeEnd.Done => "",
            PurgeEnd.GaveUp => $"; gave up on a row another transaction held ({Why}); the next run goes on",
            _ => $"; failed: {Why}",
        };
}
