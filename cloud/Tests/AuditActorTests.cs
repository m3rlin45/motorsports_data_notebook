using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

// Who acted, in a membership's audit row (#433, ruling 90; #434 B9): the data layer names the actor for the
// transaction, the trigger writes it, and nothing of it outlives the transaction on a pooled connection. A
// membership is not written by a transaction that named no actor; one written outside the services names the role
// that wrote it, never a person.
[Collection(DatabaseCollection.Name)]
public sealed class AuditActorTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private async Task<TeamOf> OneTeam()
    {
        await World.DeployAsync(cluster, Cancel);
        return await World.MakeTeamAsync(cluster, "alpha", Cancel);
    }

    private async Task<Guid> PersonAsync(TeamOf team)
    {
        var person = Guid.CreateVersion7();
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync("insert into team.person (team_id, id, name) values (@team, @person, 'A driver')", Cancel, ("team", team.Team), ("person", person));
        return person;
    }

    private async Task<NewMembership> NewAsync(TeamOf team)
    {
        var user = Guid.CreateVersion7();
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync("insert into account.user_account (id, email) values (@user, @email)", Cancel, ("user", user), ("email", $"member@{user:N}.example"));
        return new(team.Team, Guid.CreateVersion7(), await PersonAsync(team), user, "viewer");
    }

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

    public static TheoryData<string> Kinds => [.. Actor.Kinds];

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

    // Reuse the same session without a pool reset to prove the actor is transaction-local.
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

internal static class ActorProbes
{
    public static readonly Statement<None, None> SetForTheSession = Statement<None, None>.Read(
        "select set_config('audit.actor_kind', 'left on the session', false)"
    );

    public static readonly Statement<None, Backend> Session = Statement<None, Backend>.Read("select pg_backend_pid() as pid");

    public static readonly Statement<NewMembership, None> PlainMembership = Statement<NewMembership, None>.Write(Security.Critical,
        "insert into team.membership (team_id, id, person_id, user_id, role) values (@team, @Id, @Person, @User, @Role)"
    );
}

internal sealed record Backend(int Pid);
