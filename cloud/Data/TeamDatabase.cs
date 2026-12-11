using Npgsql;

namespace InfernoCloud.Data;

/// <summary>
/// The web server's one way into the main database (#443 K10.3, K10.4: "one way in"): a request
/// made by a sign-in is one transaction as the web server's role, entered by the guard with the
/// hash of the sign-in's token. The guard resolves the team; the request is handed a
/// <see cref="TeamRequest"/> that gives every statement that team, so no feature can name one.
/// </summary>
/// <param name="database">The main database, signed in to as the web server's login.</param>
public sealed class TeamDatabase(MainDatabase database)
{
    /// <summary>The role the web server's login takes in every transaction (Schema/Roles.cs).</summary>
    internal const string Role = "team_role";

    /// <summary>The SQLSTATE the guard refuses with.</summary>
    internal const string GuardState = PostgresErrorCodes.InvalidAuthorizationSpecification;

    /// <summary>
    /// The guard's message when the hash admits to nothing: no sign-in, or one that has ended, or
    /// a membership or a team that has. Its other refusals under the same SQLSTATE (the
    /// transaction's isolation, an entry made twice) are faults of the server's own and are thrown.
    /// </summary>
    internal const string GuardRefused = "guard: refused";

    /// <summary>
    /// The way in's own statements: the guard's three functions, sent by this class alone. They
    /// are constants of the data layer, as the role a transaction takes is, and not statements of
    /// <see cref="TeamSql"/>: no request sends them, and the statement check (#443 K10.4, slice 6
    /// of #434), which refuses any function of ours in a request's statement, does not read them.
    /// </summary>
    private const string Enter = "select person_id, role, scoped, fresh from guard.enter(@Hash)";

    /// <inheritdoc cref="Enter"/>
    private const string Entered = "select guard.team_id() as team_id, guard.team_name() as team_name";

    /// <summary>
    /// One request of a sign-in's: the transaction, the role, the guard entered with
    /// <paramref name="hash"/> (who the sign-in is, then the team it resolves to and the team's
    /// name), then <paramref name="work"/> with what the guard answered.
    /// Committed when the work returns (the guard writes the sign-in's last use, at most once a
    /// day), rolled back when it throws.
    /// </summary>
    /// <param name="hash">The SHA-256 of the sign-in's token: never the token itself.</param>
    /// <param name="work">What the request does, through the <see cref="TeamRequest"/> it is handed.</param>
    /// <returns>
    /// What the work answered; or that the hash admits to nothing (signed out), and the work was
    /// not run. Nothing is written then.
    /// </returns>
    /// <exception cref="DatabaseException">The database refused otherwise, or could not be reached.</exception>
    public Task<Entry<T>> InRequestAsync<T>(byte[] hash, Func<TeamRequest, Task<T>> work, CancellationToken cancel) =>
        database.InTransactionAsync<Entry<T>>(
            Role,
            async transaction =>
            {
                Admission admission;
                try
                {
                    admission = await transaction.WayInAsync<Admission>(Enter, new GuardEntry(hash));
                }
                catch (PostgresException refused) when (refused.SqlState == GuardState && refused.MessageText == GuardRefused)
                {
                    // The answer is "signed out"; the transaction can do nothing more.
                    transaction.Abandon();
                    return Entry<T>.SignedOut.Instance;
                }

                // Ended between the two statements, or the team's registry row gone: the same answer.
                if (await transaction.WayInAsync<EnteredTeam>(Entered, null) is not { TeamId: { } team, TeamName: { } name })
                {
                    transaction.Abandon();
                    return Entry<T>.SignedOut.Instance;
                }

                return new Entry<T>.Admitted(await work(new TeamRequest(transaction, team, name, admission)));
            },
            cancel
        );
}

/// <summary>What came of a request's entry: the work's answer, or signed out.</summary>
/// <typeparam name="T">What the work answers.</typeparam>
public abstract record Entry<T>
{
    private Entry() { }

    /// <summary>The guard admitted the sign-in, and the work answered.</summary>
    public sealed record Admitted(T Answer) : Entry<T>;

    /// <summary>The hash admits to nothing: the sign-in is not there, has ended, or no longer admits to its team.</summary>
    public sealed record SignedOut : Entry<T>
    {
        private SignedOut() { }

        /// <summary>The one value.</summary>
        public static SignedOut Instance { get; } = new();
    }
}

/// <summary>
/// A request inside its transaction, entered by the guard (<see cref="TeamDatabase.InRequestAsync{T}"/>):
/// who the guard admitted, and the way its statements are sent, each given the team the guard
/// resolved as <c>@team</c>. Statements are the constants of <see cref="TeamSql"/>.
/// </summary>
public sealed class TeamRequest
{
    private readonly Transaction transaction;

    internal TeamRequest(Transaction transaction, Guid team, string teamName, Admission admission)
    {
        this.transaction = transaction;
        Team = team;
        TeamName = teamName;
        Person = admission.PersonId;
        Role = admission.Role;
        Scoped = admission.Scoped;
        Fresh = admission.Fresh;
    }

    /// <summary>The team the guard resolved: never a value of the request.</summary>
    public Guid Team { get; }

    /// <summary>The team's name in the registry, which the guard answers (the web server's role reads nothing of the registry).</summary>
    public string TeamName { get; }

    /// <summary>The team's record of the signed-in person.</summary>
    public Guid Person { get; }

    /// <summary>The person's role in the team.</summary>
    public string Role { get; }

    /// <summary>Whether the member is held to a scope.</summary>
    public bool Scoped { get; }

    /// <summary>Whether the sign-in was asserted within the last five minutes.</summary>
    public bool Fresh { get; }

    /// <summary>Runs a statement that answers no rows.</summary>
    /// <returns>How many rows it wrote.</returns>
    public Task<int> RunAsync<TArguments>(Statement<TArguments, None> statement, TArguments arguments)
        where TArguments : notnull => transaction.RunAsync(statement, arguments, Team);

    /// <summary>Runs a statement that answers exactly one row.</summary>
    public Task<TRow> ReadOneAsync<TArguments, TRow>(Statement<TArguments, TRow> statement, TArguments arguments)
        where TArguments : notnull => transaction.ReadOneAsync(statement, arguments, Team);

    /// <summary>Runs a statement that answers one row or none.</summary>
    /// <returns>The row, or null when it answered none.</returns>
    public Task<TRow?> ReadOptionalAsync<TArguments, TRow>(Statement<TArguments, TRow> statement, TArguments arguments)
        where TArguments : notnull
        where TRow : class => transaction.ReadOptionalAsync(statement, arguments, Team);

    /// <summary>Runs a statement and reads every row it answers.</summary>
    public Task<IReadOnlyList<TRow>> ReadAsync<TArguments, TRow>(Statement<TArguments, TRow> statement, TArguments arguments)
        where TArguments : notnull => transaction.ReadAsync(statement, arguments, Team);
}

/// <summary>The hash of a sign-in's token, as the guard is handed it.</summary>
internal sealed record GuardEntry(byte[] Hash);

/// <summary>What the guard answers of a sign-in it admits.</summary>
/// <param name="PersonId">The team's record of the signed-in person.</param>
/// <param name="Role">The person's role in the team.</param>
/// <param name="Scoped">Whether the member is held to a scope.</param>
/// <param name="Fresh">Whether the sign-in was asserted within the last five minutes.</param>
internal sealed record Admission(Guid PersonId, string Role, bool Scoped, bool Fresh);

/// <summary>The team the guard resolved and its registry name; each null when the sign-in no longer admits.</summary>
internal sealed record EnteredTeam(Guid? TeamId, string? TeamName);
