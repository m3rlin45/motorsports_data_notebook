using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The job runner's clearing of closed invitations' addresses (#434 B8; #443 K3.3), run as the job
/// runs it: under the runner's login and role, team by team, an invitation a transaction. An
/// invitation not accepted, revoked or expired, and made over 25 hours ago, loses its address, and
/// not a minute before; every other row of every table is as it was, and the counts by address and
/// by team are what they were. The role sees no open invitation and can only clear an address.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class ClearAddressTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly Logins Logins = TestCluster.Logins;

    /// <summary>A run of the clearing, as the job runs it, on a way to the database of the runner's own: what it said.</summary>
    private async Task<string> ClearAsync()
    {
        await using var database = cluster.Service(Logins.Jobs, pool: ConnectionBudget.Job);
        return (await new SystemDatabase(database).ClearAddressesAsync(Cancel)).ToString();
    }

    /// <summary>Every row of the account's, the team's and the operator's tables, a line each, as JSON, but for the migration's own records.</summary>
    internal static async Task<List<string>> EveryRowAsync(NpgsqlConnection look)
    {
        var tables = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
                and c.oid not in ('operator.schema_version'::regclass, 'operator.policy_script'::regclass)
            """,
            Cancel
        );
        var rows = new List<string>();
        foreach (var table in tables)
        {
            rows.AddRange(await look.ScalarAsync<string[]>($"select coalesce(array_agg('{table} ' || to_jsonb(t)::text), '{{}}') from {table} t", Cancel));
        }

        return [.. rows.Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// The counts an invitation is held to (Invitations.cs; #433, ruling 98), as the sign-in
    /// service's statements count: each address's over the last 24 hours, each team's and the
    /// environment's from the start of the UTC day.
    /// </summary>
    private static Task<string[]> CountsAsync(NpgsqlConnection look, string[] addresses) =>
        look.ScalarAsync<string[]>(
            """
            with since as (select now() - interval '24 hours' as address, date_trunc('day', now(), 'UTC') as day)
            select array_agg(line order by line) from (
                select 'address ' || a || ': ' || (select count(*) from team.invitation where email = a and created_at >= (select address from since)) as line
                from unnest(@addresses) as a
                union all
                select 'team ' || team_id || ': ' || count(*) filter (where created_at >= (select day from since))
                from team.invitation group by team_id
                union all
                select 'environment: ' || count(*) from team.invitation where created_at >= (select day from since)
            ) counted
            """,
            Cancel,
            ("addresses", addresses)
        );

    /// <summary>An invitation of the team to a made-up address, as the members page makes one, aged and closed as given.</summary>
    internal static Task PlantAsync(
        NpgsqlConnection hand,
        Guid team,
        Guid id,
        string address,
        string made,
        string expires,
        string? revoked = null,
        Guid? person = null,
        string role = "driver"
    ) =>
        hand.RunAsync(
            $"""
            insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, created_at, expires_at, revoked_at)
            values (@team, @id, @email, @role, @person, case when @role <> 'owner' then @id end, @hash,
                now() - interval '{made}', now() + interval '{expires}', {(revoked is null ? "null" : $"now() - interval '{revoked}'")})
            """,
            Cancel,
            ("team", team),
            ("id", id),
            ("email", address),
            ("role", role),
            ("person", (object?)person ?? DBNull.Value),
            ("hash", World.MadeUp())
        );

    /// <summary>
    /// In two teams, invitations either side of a day and an hour, revoked, expired, both or
    /// neither, an owner's among them: those closed and made over 25 hours ago lose their address;
    /// those made 24 hours 59 minutes ago, those still open however old, and those that hold no
    /// address keep what they have. Every other row of every table is as it was, and so is every
    /// count. The second run clears nothing.
    /// </summary>
    [Fact]
    public async Task EachClosedInvitationLosesItsAddressADayAndAnHourOnAndNoOther()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var cleared = new List<Guid>();
        var addresses = new HashSet<string>(StringComparer.Ordinal);
        await using var source = cluster.AsSuperuser();
        await using var look = await source.OpenConnectionAsync(Cancel);
        foreach (var team in new[] { alpha.Team, bravo.Team })
        {
            async Task Plant(bool clears, string made, string expires, string? revoked = null, string role = "driver", string? address = null)
            {
                var id = Guid.CreateVersion7();
                if (clears)
                {
                    cleared.Add(id);
                }

                addresses.Add(address ?? $"invited-{id:N}@example.com");
                await PlantAsync(look, team, id, address ?? $"invited-{id:N}@example.com", made, expires, revoked, role: role);
            }

            // Closed and made over 25 hours ago: cleared.
            await Plant(true, "25 hours 1 minute", "6 days", revoked: "1 minute");
            await Plant(true, "26 hours", "-1 hour");
            await Plant(true, "8 days", "-1 day", revoked: "7 days");
            await Plant(true, "26 hours", "-2 hours", role: "owner");
            // Made a minute short of 25 hours, or still open however old: kept.
            await Plant(false, "24 hours 59 minutes", "6 days", revoked: "1 minute");
            await Plant(false, "24 hours 59 minutes", "-1 minute");
            await Plant(false, "26 hours", "1 minute");
            await Plant(false, "8 days", "1 hour");
            // Three to one address, one of them cleared: the address's count is of the last 24 hours.
            await Plant(true, "30 hours", "-1 hour", address: "thrice@example.com");
            await Plant(false, "2 hours", "6 days", address: "thrice@example.com");
            await Plant(false, "1 hour", "6 days", revoked: "30 minutes", address: "thrice@example.com");
        }

        // Closed long ago and holding no address already: nothing to clear.
        await look.RunAsync("update team.invitation set email = null where id = @id", Cancel, ("id", cleared[^1]));
        cleared.RemoveAt(cleared.Count - 1);

        List<string> expected;
        await using (var undone = await look.BeginTransactionAsync(Cancel))
        {
            await look.RunAsync("update team.invitation set email = null where id = any(@ids)", Cancel, ("ids", cleared.ToArray()));
            expected = await EveryRowAsync(look);
            await undone.RollbackAsync(Cancel);
        }

        var counts = await CountsAsync(look, [.. addresses]);
        Assert.Equal($"addresses of closed invitations: {cleared.Count} cleared, none left; teams: 2 finished, 0 given up, 0 failed", await ClearAsync());
        Assert.Equal(expected, await EveryRowAsync(look));
        Assert.Equal(counts, await CountsAsync(look, [.. addresses]));
        Assert.Equal(9, cleared.Count);

        Assert.Equal("addresses of closed invitations: 0 cleared, none left; teams: 2 finished, 0 given up, 0 failed", await ClearAsync());
        Assert.Equal(expected, await EveryRowAsync(look));
    }

    /// <summary>
    /// A team whose statement fails is counted as failed and left to the next run, and the next
    /// team is still cleared; the run says how many teams ended each way and names none of them.
    /// </summary>
    [Fact]
    public async Task AFailedTeamIsCountedAndTheNextTeamIsStillCleared()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var (refused, other) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await using var source = cluster.AsSuperuser();
        await using var look = await source.OpenConnectionAsync(Cancel);
        // The team the run comes to first fails, so that the one after it is reached only by going on.
        var first = await look.ScalarAsync<Guid>("select id from operator.team where id = any(@teams) order by id limit 1", Cancel, ("teams", new[] { alpha.Team, bravo.Team }));
        var then = first == alpha.Team ? bravo.Team : alpha.Team;
        await PlantAsync(look, first, refused, "refused@example.com", "26 hours", "-1 hour");
        await PlantAsync(look, then, other, "other@example.com", "26 hours", "-1 hour");
        // A failure of the test's own, in that team alone: neither a wait nor a deadlock.
        await look.RunAsync(
            $"""
            create function public.refuse_a_team() returns trigger language plpgsql as $$ begin raise exception 'the test refuses this team'; end $$;
            create trigger refuse_a_team before update on team.invitation for each row when (old.team_id = '{first}') execute function public.refuse_a_team();
            """,
            Cancel
        );

        var said = await ClearAsync();
        Assert.Equal(
            "addresses of closed invitations: 1 cleared, then failed: the database refused (P0001 the test refuses this team); teams: 1 finished, 0 given up, 1 failed",
            said
        );
        Assert.DoesNotContain(alpha.Team.ToString(), said, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(bravo.Team.ToString(), said, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("none", await look.ScalarAsync<string>("select coalesce(email, 'none') from team.invitation where id = @id", Cancel, ("id", other)));
        Assert.Equal("refused@example.com", await look.ScalarAsync<string>("select coalesce(email, 'none') from team.invitation where id = @id", Cancel, ("id", refused)));

        await look.RunAsync("drop trigger refuse_a_team on team.invitation; drop function public.refuse_a_team()", Cancel);
        Assert.Equal("addresses of closed invitations: 1 cleared, none left; teams: 2 finished, 0 given up, 0 failed", await ClearAsync());
        Assert.Equal("none", await look.ScalarAsync<string>("select coalesce(email, 'none') from team.invitation where id = @id", Cancel, ("id", refused)));
    }

    /// <summary>
    /// A team's closed invitations are cleared by the one update a run sends it, however many, and
    /// the sweep's most of a kind (<see cref="SystemDatabase.MostOfAKind"/>) does not apply; the next
    /// run finds none.
    /// </summary>
    [Fact]
    public async Task ATeamsClosedInvitationsAreClearedInOneUpdate()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var source = cluster.AsSuperuser();
        await using var look = await source.OpenConnectionAsync(Cancel);
        await look.RunAsync(
            """
            insert into team.invitation (team_id, id, email, role, invited_by, token_hash, created_at, expires_at)
            select @team, uuidv7(), 'invited-' || n || '@example.com', 'driver', @team, sha256(n::text::bytea), now() - interval '2 days', now() - interval '1 day'
            from generate_series(1, @count) n
            """,
            Cancel,
            ("team", alpha.Team),
            ("count", SystemDatabase.MostOfAKind + 1)
        );

        Assert.Equal(
            $"addresses of closed invitations: {SystemDatabase.MostOfAKind + 1} cleared, none left; teams: 1 finished, 0 given up, 0 failed",
            await ClearAsync()
        );
        Assert.Equal(0L, await look.ScalarAsync<long>("select count(*) from team.invitation where email like 'invited-%'", Cancel));
        Assert.Equal("addresses of closed invitations: 0 cleared, none left; teams: 1 finished, 0 given up, 0 failed", await ClearAsync());
    }

    /// <summary>
    /// The runner's role sees, of the invitations, those closed over 25 hours ago, and of those the
    /// columns that say so, and no address; it may set the address to null and nothing else, and
    /// nothing of an open invitation, even by an update that names no column of the row, which
    /// needs no right to read it and to which only the update's own policy applies. Of the registry
    /// it reads the ids. Its login, without the role, reads nothing of either.
    /// </summary>
    [Fact]
    public async Task TheRunnersRoleSeesOnlyClosedInvitationsAndOnlyClearsTheirAddress()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var (closed, open, young) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await using (var source = cluster.AsSuperuser())
        await using (var hand = await source.OpenConnectionAsync(Cancel))
        {
            await PlantAsync(hand, alpha.Team, closed, "closed@example.com", "26 hours", "-1 hour");
            await PlantAsync(hand, alpha.Team, open, "open@example.com", "26 hours", "6 days");
            await PlantAsync(hand, alpha.Team, young, "young@example.com", "1 hour", "6 days", revoked: "30 minutes");
        }

        await using var runner = cluster.As(Logins.Jobs);

        async Task<(PostgresException? Refused, object? Answer)> AsRole(string statement, bool role = true, bool commit = false)
        {
            await using var connection = await runner.OpenConnectionAsync(Cancel);
            await using var transaction = await connection.BeginTransactionAsync(Cancel);
            try
            {
                if (role)
                {
                    await connection.RunAsync($"set local role {SystemDatabase.Role}", Cancel);
                }

                (string, object)[] named = [("closed", closed), ("open", open), ("young", young), ("team", alpha.Team)];
                await using var command = new NpgsqlCommand(statement, connection);
                foreach (var (name, value) in named.Where(parameter => statement.Contains($"@{parameter.Item1}", StringComparison.Ordinal)))
                {
                    command.Parameters.AddWithValue(name, value);
                }

                var answer = statement.StartsWith("select", StringComparison.Ordinal) ? await command.ExecuteScalarAsync(Cancel) : await command.ExecuteNonQueryAsync(Cancel);
                if (commit)
                {
                    await transaction.CommitAsync(Cancel);
                }

                return (null, answer);
            }
            catch (PostgresException refused)
            {
                return (refused, null);
            }
        }

        string[] refused =
        [
            "select token_hash from team.invitation",
            "select role from team.invitation",
            "select person_id from team.invitation",
            "select invited_by from team.invitation",
            "select scoped from team.invitation",
            "select guardian_consent_at from team.invitation",
            "select * from team.invitation",
            // No address, and no id: it reads neither, and tests neither.
            "select email from team.invitation",
            "select count(*) from team.invitation where email is not null",
            "select id from team.invitation",
            "update team.invitation set revoked_at = now() where team_id = @team",
            "update team.invitation set expires_at = now() where team_id = @team",
            "update team.invitation set accepted_at = now(), email = null where team_id = @team",
            "delete from team.invitation where team_id = @team",
            "insert into team.invitation (team_id, email, role, token_hash, expires_at) values (@team, null, 'owner', sha256('x'), now())",
            // Of the registry, the purge's columns alone (PurgeTests): never a name or why a team
            // was suspended, and no column written but the status, by the one move its trigger
            // allows the runner.
            "select name from operator.team",
            "select status_reason from operator.team",
            "select * from operator.team",
            "update operator.team set status = 'active'",
            "update operator.team set purge_after = now()",
            "update operator.team set name = 'x'",
            // Of people and memberships, the purge's columns alone, and those of a team being
            // purged (PurgeTests).
            "select name from team.person",
            "select role from team.membership",
            "select support_reason from team.membership",
            // A row the policies let it write must leave no address: one put back is refused.
            "update team.invitation set email = 'someone@example.com'",
        ];
        foreach (var statement in refused)
        {
            Assert.True((await AsRole(statement)).Refused?.SqlState is PostgresErrorCodes.InsufficientPrivilege, statement);
        }

        // Of the three it sees the one closed a day and an hour ago.
        Assert.Equal(1L, (await AsRole("select count(*) from team.invitation")).Answer);
        Assert.Equal(1L, (await AsRole("select count(*) from team.invitation where team_id = @team")).Answer);
        Assert.Null((await AsRole("select team_id, created_at, expires_at, accepted_at, revoked_at from team.invitation")).Refused);
        Assert.Equal(1L, (await AsRole("select count(*) from operator.team where id = @team")).Answer);

        // An update that names no column of the row: the update's own policy alone keeps it to
        // the closed invitation, and the open and the young one keep their addresses.
        Assert.Equal(1, (await AsRole("update team.invitation set email = null", commit: true)).Answer);
        await using (var source = cluster.AsSuperuser())
        await using (var look = await source.OpenConnectionAsync(Cancel))
        {
            foreach (var (id, address) in new[] { (closed, "none"), (open, "open@example.com"), (young, "young@example.com") })
            {
                Assert.Equal(address, await look.ScalarAsync<string>("select coalesce(email, 'none') from team.invitation where id = @id", Cancel, ("id", id)));
            }
        }

        // Cleared, it is left out of every later update, which writes nothing.
        Assert.Equal(0, (await AsRole("update team.invitation set email = null")).Answer);

        // The login itself inherits nothing from its role.
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await AsRole("select id from team.invitation", role: false)).Refused?.SqlState);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await AsRole("select id from operator.team", role: false)).Refused?.SqlState);
    }
}
