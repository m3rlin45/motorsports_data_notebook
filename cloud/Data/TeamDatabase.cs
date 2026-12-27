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

    private const string Enter = "select person_id, role, scoped, fresh, null::text as client, false as read_only from guard.enter(@Hash)";

    // A linked client's way in (#972): the guard admits a browser's sign-in by the one and a client's by the other.
    private const string EnterClient = "select person_id, role, scoped, fresh, cli as client, read_only from guard.enter_cli(@Hash)";

    // A linked uploader's (#969), which asks in the client's form.
    private const string EnterUploader = "select person_id, role, scoped, fresh, uploader as client, false as read_only from guard.enter_uploader(@Hash)";

    private const string Entered = "select guard.team_id() as team_id, guard.team_name() as team_name";

    private const string EnteredClient = "select guard.cli_team_id(false) as team_id, guard.team_name() as team_name";

    private const string EnteredUploader = "select guard.uploader_team_id() as team_id, guard.team_name() as team_name";

    // One request of a sign-in's: the transaction, the role, the guard entered with `hash` (who the sign-in is,
    // then the team it resolves to and the team's name), then `work` with what the guard answered. Committed when
    // the work returns (the guard writes the sign-in's last use, at most once a day), rolled back when it throws.
    // What the work answered; or that the hash admits to nothing (signed out), and the work was not run. Nothing
    // is written then. `client`: the request had a linked program's form, which does not say the kind: a client's sign-in is
    // tried, then an uploader's where the route admits one. `asks`: the route's declaration, held to here
    // alone: a client that only reads is refused a change, and a member it does not admit is forbidden, both before the
    // work, and so before anything the route does outside the database.
    // DatabaseException: The database refused otherwise, could not be reached, or the client only reads (`IsReadOnly`).
    public async Task<Entry<T>> InRequestAsync<T>(
        byte[] hash, Permission asks, Func<TeamRequest, Task<T>> work, CancellationToken cancel, bool client = false
    )
    {
        var entry = await EnterAsync(hash, asks, work, client ? Kinds.Cli : Kinds.Browser, cancel);
        return client && entry is Entry<T>.SignedOut && asks.Kinds.HasFlag(Kinds.Uploader) ? await EnterAsync(hash, asks, work, Kinds.Uploader, cancel) : entry;
    }

    private Task<Entry<T>> EnterAsync<T>(byte[] hash, Permission asks, Func<TeamRequest, Task<T>> work, Kinds kind, CancellationToken cancel) =>
        database.InTransactionAsync<Entry<T>>(
            Role,
            async transaction =>
            {
                Admission admission;
                try
                {
                    admission = kind switch
                    {
                        Kinds.Cli => await transaction.WayInAsync<Admission>(EnterClient, new GuardEntry(hash)),
                        Kinds.Uploader => await transaction.WayInAsync<Admission>(EnterUploader, new GuardEntry(hash)),
                        _ => await transaction.WayInAsync<Admission>(Enter, new GuardEntry(hash)),
                    };
                }
                catch (PostgresException refused) when (refused.SqlState == GuardState && refused.MessageText == GuardRefused)
                {
                    // The answer is "signed out"; the transaction can do nothing more.
                    transaction.Abandon();
                    return Entry<T>.SignedOut.Instance;
                }

                var entered = kind switch
                {
                    Kinds.Cli => await transaction.WayInAsync<EnteredTeam>(EnteredClient, null),
                    Kinds.Uploader => await transaction.WayInAsync<EnteredTeam>(EnteredUploader, null),
                    _ => await transaction.WayInAsync<EnteredTeam>(Entered, null),
                };
                if (entered is not { TeamId: { } team, TeamName: { } name })
                {
                    transaction.Abandon();
                    return Entry<T>.SignedOut.Instance;
                }

                if (asks.Changes && admission.ReadOnly)
                {
                    throw new DatabaseException("the client was linked read-only", PostgresErrorCodes.ReadOnlySqlTransaction);
                }

                var request = new TeamRequest(transaction, team, name, admission, kind);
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

    private readonly Kinds kind;

    internal Task<string> EnteredAsync(string operation) => TeamDatabase.EnteredAsync(transaction, operation);

    internal TeamRequest(Transaction transaction, Guid team, string teamName, Admission admission, Kinds kind)
    {
        this.transaction = transaction;
        this.kind = kind;
        Team = team;
        TeamName = teamName;
        Person = admission.PersonId;
        Role = admission.Role;
        Scoped = admission.Scoped;
        Fresh = admission.Fresh;
        Client = admission.Client;
    }

    public Guid Team { get; }

    public string TeamName { get; }

    public Guid Person { get; }

    public string Role { get; }

    public bool Scoped { get; }

    public bool Fresh { get; }

    // The linked program's name; null in a browser's request.
    public string? Client { get; }

    public bool May(Permission asks) => asks.Admits(Role, Scoped, kind);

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

internal sealed record Admission(Guid PersonId, string Role, bool Scoped, bool Fresh, string? Client, bool ReadOnly);

internal sealed record EnteredTeam(Guid? TeamId, string? TeamName);
