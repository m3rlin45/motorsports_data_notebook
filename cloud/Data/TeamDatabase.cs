using Npgsql;

namespace InfernoCloud.Data;

// The web server's one way into the main database (#443 K10.3, K10.4: "one way in"): a request made by a sign-in
// is one transaction as the web server's role, entered by the guard with the hash of the sign-in's token. The
// guard resolves the team; the request is handed a `TeamRequest` that gives every statement that team, so no
// feature can name one.
public sealed partial class TeamDatabase(MainDatabase database)
{
    internal const string Role = "team_role";

    internal const string GuardState = PostgresErrorCodes.InvalidAuthorizationSpecification;

    internal const string GuardRefused = "guard: refused";

    private const string Enter = "select person_id, role, scoped, fresh from guard.enter(@Hash)";

    private const string Entered = "select guard.team_id() as team_id, guard.team_name() as team_name";

    // One request of a sign-in's: the transaction, the role, the guard entered with `hash` (who the sign-in is,
    // then the team it resolves to and the team's name), then `work` with what the guard answered. Committed when
    // the work returns (the guard writes the sign-in's last use, at most once a day), rolled back when it throws.
    // What the work answered; or that the hash admits to nothing (signed out), and the work was not run. Nothing
    // is written then. `asks`: the route's declaration, held to here alone: a member it does not admit is forbidden
    // before the work, and so before anything the route does outside the database.
    // DatabaseException: The database refused otherwise, or could not be reached.
    public Task<Entry<T>> InRequestAsync<T>(byte[] hash, Permission asks, Func<TeamRequest, Task<T>> work, CancellationToken cancel) =>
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

                if (await transaction.WayInAsync<EnteredTeam>(Entered, null) is not { TeamId: { } team, TeamName: { } name })
                {
                    transaction.Abandon();
                    return Entry<T>.SignedOut.Instance;
                }

                var request = new TeamRequest(transaction, team, name, admission);
                return request.May(asks) ? new Entry<T>.Admitted(await work(request)) : new Entry<T>.Forbidden();
            },
            cancel
        );
}

public abstract record Entry<T>
{
    private Entry() { }

    public sealed record Admitted(T Answer) : Entry<T>;

    public sealed record Forbidden : Entry<T>;

    public sealed record SignedOut : Entry<T>
    {
        private SignedOut() { }

        public static SignedOut Instance { get; } = new();
    }
}

public sealed class TeamRequest
{
    private readonly Transaction transaction;

    internal Task<string> EnteredAsync(string operation) => TeamDatabase.EnteredAsync(transaction, operation);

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

    public Guid Team { get; }

    public string TeamName { get; }

    public Guid Person { get; }

    public string Role { get; }

    public bool Scoped { get; }

    public bool Fresh { get; }

    public bool May(Permission asks) => asks.Admits(Role, Scoped);

    public Task<int> RunAsync<TArguments>(Statement<TArguments, None> statement, TArguments arguments)
        where TArguments : notnull => transaction.RunAsync(statement, arguments, Team);

    public Task<TRow> ReadOneAsync<TArguments, TRow>(Statement<TArguments, TRow> statement, TArguments arguments)
        where TArguments : notnull => transaction.ReadOneAsync(statement, arguments, Team);

    public Task<TRow?> ReadOptionalAsync<TArguments, TRow>(Statement<TArguments, TRow> statement, TArguments arguments)
        where TArguments : notnull
        where TRow : class => transaction.ReadOptionalAsync(statement, arguments, Team);

    public Task<IReadOnlyList<TRow>> ReadAsync<TArguments, TRow>(Statement<TArguments, TRow> statement, TArguments arguments)
        where TArguments : notnull => transaction.ReadAsync(statement, arguments, Team);
}

internal sealed record GuardEntry(byte[] Hash);

internal sealed record Admission(Guid PersonId, string Role, bool Scoped, bool Fresh);

internal sealed record EnteredTeam(Guid? TeamId, string? TeamName);
