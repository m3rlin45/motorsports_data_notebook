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
    /// The most statements of ceremonies a run sends, where every other kind's is
    /// <see cref="MostOfAKind"/>: anyone may make a ceremony by begin, and the most begin lets the
    /// sign-in service's instances make in an hour, between two runs, is 2 x (2 a second x 3,600 +
    /// a burst of 20) = 14,440 (#661), well over the others' most. This is above it with room, so
    /// that a flood held at that rate is taken every hour and the table stays bounded, about
    /// 30,000 rows: a ceremony lives 5 minutes, then the hour after it expired, then up to an hour
    /// to the next run. Its transactions are each one row still, and the run longer only while a
    /// flood lasts.
    /// </summary>
    public const int MostCeremonies = 20_000;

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
        swept.Add(await SweepAsync("ceremonies", SystemSql.SweepCeremony, MostCeremonies, cancel));
        swept.Add(await SweepAsync("passes", SystemSql.SweepPass, MostOfAKind, cancel));
        swept.Add(await SweepAsync("codes", SystemSql.SweepCode, MostOfAKind, cancel));
        swept.Add(await SweepAsync("recoveries", SystemSql.SweepRecovery, MostOfAKind, cancel));
        swept.Add(await SweepAsync("changes of address", SystemSql.SweepAddressChange, MostOfAKind, cancel));
        swept.Add(await SweepAsync("uses of a sign-in that is gone", SystemSql.SweepSignInUse, MostOfAKind, cancel));
        return swept;
    }

    /// <summary>
    /// One kind: a statement a transaction until one finds nothing due. A statement that picked a
    /// row and deleted none found it gone, or no longer due, once the transaction it waited for let
    /// it go; the kind goes on, and only a statement that picks nothing says that none is left.
    /// </summary>
    /// <param name="most">The most statements of the kind the run sends.</param>
    private async Task<Swept> SweepAsync(string kind, Statement<None, SweptRow> statement, int most, CancellationToken cancel)
    {
        var rows = 0;
        try
        {
            for (var sent = 0; sent < most; sent++)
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

    /// <summary>The run sent the most statements of the kind it sends (<see cref="SystemDatabase.MostOfAKind"/>; of ceremonies <see cref="SystemDatabase.MostCeremonies"/>); the next run goes on.</summary>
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
