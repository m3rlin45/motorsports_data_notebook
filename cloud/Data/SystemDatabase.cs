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
    /// The clearing of closed invitations' addresses (<see cref="SystemSql.ClearInvitationAddress"/>):
    /// team by team through the registry, by id, a statement a transaction, each clearing at most one
    /// invitation's address, until a statement finds none of the team's left to clear. A team whose
    /// invitation another transaction holds past <see cref="LongestWait"/> is given up and left to
    /// the next run, and the next team is still cleared. A team with nothing to clear costs one
    /// statement that finds none; the statements that find an invitation, of every team together,
    /// count to <see cref="MostOfAKind"/>, so that every team is reached however many there are.
    /// </summary>
    /// <param name="cancel">Stops the clearing between two statements.</param>
    /// <returns>How many addresses were cleared, and how the clearing ended: given up where any team was.</returns>
    public async Task<Swept> ClearAddressesAsync(CancellationToken cancel)
    {
        const string kind = "addresses of closed invitations";
        var rows = 0;
        string? gaveUp = null;
        try
        {
            var found = 0;
            for (var after = Guid.Empty; ;)
            {
                var team = await database.InTransactionAsync(Role, transaction => transaction.ReadOptionalAsync(SystemSql.NextTeam, new TeamAfter(after)), cancel);
                if (team is null)
                {
                    break;
                }

                after = team.Id;
                try
                {
                    while (true)
                    {
                        if (found == MostOfAKind)
                        {
                            return new Swept(kind, rows, SweepEnd.Most, null, Cleared);
                        }

                        var one = await database.InTransactionAsync(
                            Role,
                            async transaction =>
                            {
                                await transaction.WaitAtMostAsync(LongestWait);
                                return await transaction.ReadOneAsync(SystemSql.ClearInvitationAddress, None.Value, team.Id);
                            },
                            cancel
                        );
                        if (one.Picked is null)
                        {
                            break;
                        }

                        found++;
                        if (one.Gone is not null)
                        {
                            rows++;
                        }
                    }
                }
                catch (DatabaseException waited) when (waited.SqlState is LockNotAvailable or DeadlockDetected)
                {
                    gaveUp ??= waited.Message;
                }
            }

            return new Swept(kind, rows, gaveUp is null ? SweepEnd.NoneLeft : SweepEnd.GaveUp, gaveUp, Cleared);
        }
        catch (DatabaseException failed)
        {
            return new Swept(kind, rows, SweepEnd.Failed, failed.Message, Cleared);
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
public sealed record Swept(string Kind, int Rows, SweepEnd End, string? Why, string Done = "deleted")
{
    /// <summary>The kind as a line of the run's log.</summary>
    public override string ToString() =>
        End switch
        {
            SweepEnd.NoneLeft => $"{Kind}: {Rows} {Done}, none left",
            SweepEnd.Most => $"{Kind}: {Rows} {Done}, the most a run tries; the next run goes on",
            SweepEnd.GaveUp => $"{Kind}: {Rows} {Done}, then gave up on a row another transaction held ({Why}); the next run goes on",
            _ => $"{Kind}: {Rows} {Done}, then failed: {Why}",
        };
}
