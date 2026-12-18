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
    /// The clearing of closed invitations' addresses (<see cref="SystemSql.ClearInvitationAddresses"/>):
    /// team by team through the registry, by id, one update a team in a transaction of its own. A
    /// team whose invitation another transaction holds past <see cref="LongestWait"/> is given up,
    /// and one whose update fails otherwise is failed; either is left to the next run, and the next
    /// team is still cleared. A run sends one statement a team and no more: what one holds is
    /// bounded by the invitations a team may make (<see cref="SystemSql.ClearInvitationAddresses"/>),
    /// so <see cref="MostOfAKind"/> is not needed here. The teams are counted by how they ended,
    /// and none is named: the log holds no team's id.
    /// </summary>
    /// <param name="cancel">Stops the clearing between two teams.</param>
    /// <returns>
    /// How many addresses were cleared, how many teams ended each way, and how the clearing ended:
    /// failed where any team failed, or the registry could not be read; given up where any was.
    /// </returns>
    public async Task<Swept> ClearAddressesAsync(CancellationToken cancel)
    {
        const string kind = "addresses of closed invitations";
        var (rows, finished, gaveUp, failed) = (0, 0, 0, 0);
        string? firstGaveUp = null, firstFailed = null;
        Swept Ended(SweepEnd end)
        {
            var teams = $"teams: {finished} finished, {gaveUp} given up, {failed} failed";
            return failed > 0 || end == SweepEnd.Failed
                ? new Swept(kind, rows, SweepEnd.Failed, firstFailed, Cleared, teams)
                : new Swept(kind, rows, end, end == SweepEnd.GaveUp ? firstGaveUp : null, Cleared, teams);
        }

        try
        {
            for (var after = Guid.Empty; ;)
            {
                var team = await database.InTransactionAsync(Role, transaction => transaction.ReadOptionalAsync(SystemSql.NextTeam, new TeamAfter(after)), cancel);
                if (team is null)
                {
                    return Ended(gaveUp > 0 ? SweepEnd.GaveUp : SweepEnd.NoneLeft);
                }

                after = team.Id;
                try
                {
                    rows += await database.InTransactionAsync(
                        Role,
                        async transaction =>
                        {
                            await transaction.WaitAtMostAsync(LongestWait);
                            return await transaction.RunAsync(SystemSql.ClearInvitationAddresses, None.Value, team.Id);
                        },
                        cancel
                    );
                    finished++;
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
            }
        }
        catch (DatabaseException unread)
        {
            // The registry's next team could not be read: the teams after it wait for the next run.
            firstFailed ??= unread.Message;
            return Ended(SweepEnd.Failed);
        }
    }

    /// <summary>What the clearing does to a row, in the run's log.</summary>
    private const string Cleared = "cleared";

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
    /// event of the account that marked it, and the registry's row last; and before the commit, for
    /// each break-glass still live in the team, which the anchor's cascade ends, an ending in the
    /// operator's log (<see cref="LedgerEntry.BreakGlassEnding"/>), as the operator's own end writes
    /// one. An entry that cannot be written rolls the deletion back.</item>
    /// </list>
    /// A team a run claimed and did not finish (purging) is done first, from the entry, whatever
    /// the tripwire says: nothing restores it. A team given up on (a row held past
    /// <see cref="LongestWait"/>), or whose step failed, is left to the next run, and the next team is
    /// still done. The run's log counts teams and names none.
    /// </summary>
    /// <param name="ledger">The ledger; null where the environment names none, and then nothing is claimed or deleted.</param>
    /// <param name="operatorLog">The operator's log; null where the environment names none, and then a team with a break-glass still live is left claimed, and the run fails.</param>
    /// <param name="most">The most teams due that the run claims; more than that, and it claims none (<see cref="MostPurged"/>).</param>
    /// <param name="execution">The job's execution, written in each entry, where it runs as one.</param>
    /// <param name="cancel">Stops the purge between two steps.</param>
    public async Task<Purged> PurgeAsync(ILedger? ledger, ILedger? operatorLog, int most, string? execution, CancellationToken cancel)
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
                if (await DeleteAsync(team.Id, operatorLog, execution, cancel))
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
            catch (EndingUnlogged unlogged)
            {
                failed++;
                firstFailed ??= $"the operator's log: {unlogged.Message}";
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
                $"{waiting.Count} teams are due, more than the {most} a run takes: none was taken, for a person to look; to let them through, infra/bootstrap/purge_up_to.sh ENVIRONMENT N"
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
    /// transaction, so that no anchor is ever left without its registry row. The break-glasses
    /// still live are read first and their endings written to the operator's log last, before the
    /// commit; an operator's own end of one of them meanwhile is not waited for (the job runner may
    /// not hold a membership), and then both wrote an ending, of which the team's audit rows, gone
    /// with the team, said which was made.
    /// </summary>
    /// <exception cref="EndingUnlogged">A break-glass is live and its ending could not be written: nothing is deleted.</exception>
    private Task<bool> DeleteAsync(Guid team, ILedger? operatorLog, string? execution, CancellationToken cancel) =>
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

                var breakGlasses = await transaction.ReadAsync(SystemSql.LiveBreakGlasses, None.Value, team);
                if (breakGlasses.Count > 0 && operatorLog is null)
                {
                    throw new EndingUnlogged(
                        $"a break-glass is live in a team being purged, and the environment names no operator's log ({StorageLedger.OperatorLogVariable}) to write its ending"
                    );
                }

                await transaction.RunAsync(SystemSql.PurgeSignIns, None.Value, team);
                await Stop(PurgePoint.SignInsGone, team);
                await transaction.RunAsync(SystemSql.PurgeSignInUses, None.Value);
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

                foreach (var breakGlass in breakGlasses)
                {
                    var (name, entry) = LedgerEntry.BreakGlassEnding(
                        team,
                        breakGlass.SupportPersonId,
                        breakGlass.UserId,
                        breakGlass.Id,
                        DateTimeOffset.UtcNow,
                        execution
                    );
                    try
                    {
                        if (!await operatorLog!.WriteAsync(name, entry, cancel))
                        {
                            throw new EndingUnlogged("an entry of the attempt's name was there already");
                        }
                    }
                    catch (LedgerFailed unwritten)
                    {
                        throw new EndingUnlogged(unwritten.Message);
                    }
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

/// <summary>A break-glass's ending that the purge could not write to the operator's log: why, and nothing of the entry.</summary>
public sealed class EndingUnlogged(string message) : Exception(message);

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

/// <summary>One kind of row the sweep deletes, or whose address the clearing clears, as a run left it.</summary>
/// <param name="Kind">What the rows are, in words for the run's log.</param>
/// <param name="Rows">How many went, or were cleared.</param>
/// <param name="End">How the kind ended.</param>
/// <param name="Why">Why it gave up or failed, as the data layer says it (<see cref="DatabaseException"/>); null where it did neither.</param>
/// <param name="Done">What was done to each row, in the run's log.</param>
/// <param name="Teams">How many teams ended each way, where the kind goes team by team; never which.</param>
public sealed record Swept(string Kind, int Rows, SweepEnd End, string? Why, string Done = "deleted", string? Teams = null)
{
    /// <summary>The kind as a line of the run's log.</summary>
    public override string ToString() =>
        (
            End switch
            {
                SweepEnd.NoneLeft => $"{Kind}: {Rows} {Done}, none left",
                SweepEnd.Most => $"{Kind}: {Rows} {Done}, the most a run tries; the next run goes on",
                SweepEnd.GaveUp => $"{Kind}: {Rows} {Done}, then gave up on a row another transaction held ({Why}); the next run goes on",
                _ => $"{Kind}: {Rows} {Done}, then failed: {Why}",
            }
        ) + (Teams is null ? "" : $"; {Teams}");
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

    /// <summary>The deletion's transaction, the team's sign-ins gone and their last uses not yet.</summary>
    SignInsGone,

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
