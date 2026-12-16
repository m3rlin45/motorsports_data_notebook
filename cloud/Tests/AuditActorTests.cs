using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// Who acted, in a membership's audit row (#433, ruling 90; #434 B9): the data layer names the actor
/// for the transaction, the trigger writes it, and nothing of it outlives the transaction on a
/// pooled connection. A membership is not written by a transaction that named no actor; one written
/// outside the services names the role that wrote it, never a person.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class AuditActorTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private async Task<TeamOf> OneTeam()
    {
        await World.DeployAsync(cluster, Cancel);
        return await World.MakeTeamAsync(cluster, "alpha", Cancel);
    }

    /// <summary>A person of the team with no membership yet, written by hand.</summary>
    private async Task<Guid> PersonAsync(TeamOf team)
    {
        var person = Guid.CreateVersion7();
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync("insert into team.person (team_id, id, name) values (@team, @person, 'A driver')", Cancel, ("team", team.Team), ("person", person));
        return person;
    }

    /// <summary>A membership to make for a new person of the team.</summary>
    private async Task<NewMembership> NewAsync(TeamOf team) =>
        new(team.Team, Guid.CreateVersion7(), await PersonAsync(team), Guid.CreateVersion7(), "viewer");

    /// <summary>The audit rows of one membership: who, the id or "-", and the action.</summary>
    private async Task<string> Audit(Guid membership)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<string>(
            """
            select coalesce(string_agg(concat_ws(' | ', actor_kind, coalesce(actor_id::text, '-'), action), e'\n' order by at, id), '')
            from team.audit_outbox where target_kind = 'membership' and target_id = @membership
            """,
            Cancel,
            ("membership", membership)
        );
    }

    /// <summary>Every kind the data layer names (<see cref="Actor.Kinds"/>).</summary>
    public static TheoryData<string> Kinds => [.. Actor.Kinds];

    /// <summary>
    /// Each kind of actor a transaction names is what the trigger writes: a person and an account
    /// by their id, the operator with none.
    /// </summary>
    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task AMembershipsAuditRowNamesTheActorItsTransactionNamed(string kind)
    {
        var team = await OneTeam();
        var made = await NewAsync(team);
        var actor = kind switch
        {
            Actor.PersonKind => Actor.Person(team.Person),
            Actor.UserKind => Actor.User(team.User),
            Actor.OperatorKind => Actor.Operator,
            _ => throw new InvalidOperationException($"no actor of the kind {kind} is made here"),
        };
        await using var database = cluster.Service(TestCluster.Logins.SignIn, pool: 1);

        await database.InTransactionAsync(SignInDatabase.Role, transaction => transaction.RunAsync(SignInSql.MakeMembership, made), Cancel, actor);

        Assert.Equal($"{kind} | {actor.Id?.ToString() ?? "-"} | membership made", await Audit(made.Id));
    }

    /// <summary>
    /// The sign-in service's database over a pool of one connection that the driver does not reset
    /// when it is given back (a service's pool does, <see cref="Database.Open"/>): every
    /// transaction is the same session, and what one leaves on the session the next one finds.
    /// </summary>
    private MainDatabase Unreset()
    {
        var (host, port) = cluster.Server;
        var text = new NpgsqlConnectionStringBuilder
        {
            Host = host,
            Port = port,
            Database = TestCluster.Database,
            Username = TestCluster.Logins.SignIn,
            MaxPoolSize = 1,
            SslMode = SslMode.Disable,
            NoResetOnClose = true,
        };
        return MainDatabase.Over(TestCluster.Admitted(NpgsqlDataSource.Create(text.ConnectionString), TestCluster.Logins.SignIn, 1, TimeSpan.FromSeconds(30)));
    }

    /// <summary>
    /// The actor is the transaction's alone, without the pool's reset to clear it: on one session,
    /// a transaction that named an actor and then committed, threw (rolled back) or was abandoned
    /// leaves nothing of it, and the next one's membership, written by a plain statement with no
    /// actor named, names the role that wrote it. A setting made for the session, which is not
    /// how the actor is named, does reach the next transaction there: so the session is the same,
    /// and it is the setting's being the transaction's that keeps the actor in it.
    /// </summary>
    [Fact]
    public async Task APooledConnectionCarriesNoActorToTheNextTransaction()
    {
        var team = await OneTeam();
        await using var database = Unreset();
        var sessions = new HashSet<int>();
        var named = Actor.Person(team.Person);

        async Task<int> Session(Transaction transaction) => (await transaction.ReadOneAsync(ActorProbes.Session, None.Value)).Pid;

        async Task<Guid> UnnamedAsync()
        {
            var after = await NewAsync(team);
            await database.InTransactionAsync(
                SignInDatabase.Role,
                async transaction =>
                {
                    sessions.Add(await Session(transaction));
                    return await transaction.RunAsync(ActorProbes.PlainMembership, after);
                },
                Cancel
            );
            return after.Id;
        }

        // Committed.
        var committed = await NewAsync(team);
        await database.InTransactionAsync(
            SignInDatabase.Role,
            async transaction =>
            {
                sessions.Add(await Session(transaction));
                return await transaction.RunAsync(SignInSql.MakeMembership, committed);
            },
            Cancel,
            named
        );
        Assert.Equal($"person | {team.Person} | membership made", await Audit(committed.Id));
        Assert.Equal($"database role {Roles.SignIn} | - | membership made", await Audit(await UnnamedAsync()));

        // Thrown, and so rolled back: its membership is not written either.
        var thrown = await NewAsync(team);
        await Assert.ThrowsAsync<TimeoutException>(() =>
            database.InTransactionAsync<int>(
                SignInDatabase.Role,
                async transaction =>
                {
                    sessions.Add(await Session(transaction));
                    await transaction.RunAsync(SignInSql.MakeMembership, thrown);
                    throw new TimeoutException("the work gave up");
                },
                Cancel,
                named
            )
        );
        Assert.Equal("", await Audit(thrown.Id));
        Assert.Equal($"database role {Roles.SignIn} | - | membership made", await Audit(await UnnamedAsync()));

        // Abandoned, and so rolled back.
        var abandoned = await NewAsync(team);
        await database.InTransactionAsync(
            SignInDatabase.Role,
            async transaction =>
            {
                sessions.Add(await Session(transaction));
                await transaction.RunAsync(SignInSql.MakeMembership, abandoned);
                transaction.Abandon();
                return 0;
            },
            Cancel,
            named
        );
        Assert.Equal("", await Audit(abandoned.Id));
        Assert.Equal($"database role {Roles.SignIn} | - | membership made", await Audit(await UnnamedAsync()));

        // The control: a kind set for the session is found by the next transaction.
        await database.InTransactionAsync(SignInDatabase.Role, transaction => transaction.RunAsync(ActorProbes.SetForTheSession, None.Value), Cancel);
        Assert.Equal("left on the session | - | membership made", await Audit(await UnnamedAsync()));

        Assert.Single(sessions);
    }

    /// <summary>
    /// A membership's statement is refused by a transaction that has named no actor, before it is
    /// sent: nothing is written. Named in the work, as an acceptance names the account once the
    /// passkey has named it, it is sent; named twice, the second is refused.
    /// </summary>
    [Fact]
    public async Task AMembershipIsWrittenOnlyOnceTheTransactionHasNamedWhoActs()
    {
        var team = await OneTeam();
        var made = await NewAsync(team);
        await using var database = cluster.Service(TestCluster.Logins.SignIn, pool: 1);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            database.InTransactionAsync(SignInDatabase.Role, transaction => transaction.RunAsync(SignInSql.MakeMembership, made), Cancel)
        );
        Assert.Contains("named who acts", refused.Message);
        Assert.Equal("", await Audit(made.Id));
        await using (var look = cluster.AsSuperuser())
        {
            Assert.Equal(0L, await look.ScalarAsync<long>("select count(*) from team.membership where id = @id", Cancel, ("id", made.Id)));
        }

        var twice = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            database.InTransactionAsync(
                SignInDatabase.Role,
                async transaction =>
                {
                    await transaction.ActAsAsync(Actor.User(team.User));
                    return await transaction.RunAsync(SignInSql.MakeMembership, made);
                },
                Cancel,
                Actor.Operator
            )
        );
        Assert.Contains("named its actor (operator) already", twice.Message);
        Assert.Equal("", await Audit(made.Id));

        await database.InTransactionAsync(
            SignInDatabase.Role,
            async transaction =>
            {
                await transaction.ActAsAsync(Actor.User(team.User));
                return await transaction.RunAsync(SignInSql.MakeMembership, made);
            },
            Cancel
        );
        Assert.Equal($"user | {team.User} | membership made", await Audit(made.Id));
    }

    /// <summary>
    /// A membership changed outside the services, by a login that names no actor (here the
    /// tables' owner), names the role that wrote it and no id: it never looks like a person's. The
    /// owner's membership itself was made by accepting the invitation, which names the account.
    /// </summary>
    [Fact]
    public async Task AMembershipChangedOutsideTheServicesNamesTheRoleThatChangedIt()
    {
        var team = await OneTeam();

        await World.AsAsync(
            cluster,
            TestCluster.Logins.Migrator,
            Roles.Migrator,
            connection => connection.RunAsync("update team.membership set ends_at = null where id = @id", Cancel, ("id", team.Membership)),
            Cancel
        );

        Assert.Equal(
            $"""
            user | {team.User} | membership made
            database role {Roles.Migrator} | - | membership changed
            """.ReplaceLineEndings("\n"),
            await Audit(team.Membership)
        );
    }
}

/// <summary>Statements of these tests' own, which the build's scan never reads.</summary>
internal static class ActorProbes
{
    /// <summary>A kind of actor set for the session, not the transaction: what the data layer never does.</summary>
    public static readonly Statement<None, None> SetForTheSession = Statement<None, None>.Of(
        "select set_config('audit.actor_kind', 'left on the session', false)"
    );

    /// <summary>The session a transaction is on.</summary>
    public static readonly Statement<None, Backend> Session = Statement<None, Backend>.Of("select pg_backend_pid() as pid");

    /// <summary>A membership written by a plain statement, which names no actor: as a write made outside the rule would be.</summary>
    public static readonly Statement<NewMembership, None> PlainMembership = Statement<NewMembership, None>.Of(
        "insert into team.membership (team_id, id, person_id, user_id, role) values (@team, @Id, @Person, @User, @Role)"
    );
}

/// <summary>A session, by its server process.</summary>
internal sealed record Backend(int Pid);
