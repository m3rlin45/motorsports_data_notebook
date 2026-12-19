using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;
using Holding = InfernoCloud.Tests.ClearAddressLockTests.Holding;

namespace InfernoCloud.Tests;

/// <summary>
/// The job runner's deletion of sign-ins ended over 30 days ago (#615), a kind of its sweep, run
/// as the job runs it: a sign-in revoked or past its end over 30 days ago goes, and its last use
/// with it in the same run; one ended less long ago, one that only went unused and a live one stay;
/// every other row of every table is as it was. The trigger on the table holds the runner's
/// delete to those rows, whatever it sends.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class SignInAgeTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly Logins Logins = TestCluster.Logins;

    /// <summary>What a run of the sweep said of the sign-ins and of their uses.</summary>
    private async Task<string[]> SweepAsync()
    {
        await using var database = cluster.Service(Logins.Jobs, pool: ConnectionBudget.Job);
        return [.. (await new SystemDatabase(database).SweepAsync(Cancel)).Select(kind => kind.ToString()).Where(said => said.Contains("sign-in", StringComparison.Ordinal))];
    }

    /// <summary>
    /// A browser sign-in of the account to the team, made by hand as the sign-in service leaves
    /// one, with its last use: revoked the given time ago or not at all, ending the given time from
    /// now (a time ago when it starts with a minus), last used the given time ago. Its id.
    /// </summary>
    internal static async Task<Guid> PlantAsync(NpgsqlConnection hand, Guid user, Guid team, string? revoked, string ends, string used = "1 day")
    {
        var id = Guid.CreateVersion7();
        await hand.RunAsync(
            $"""
            insert into account.sign_in (id, user_id, team_id, kind, credential_hash, created_at, expires_at, revoked_at)
            values (@id, @user, @team, 'browser', @hash, now() - interval '100 days', {(ends.StartsWith('-') ? $"now() - interval '{ends[1..]}'" : $"now() + interval '{ends}'")}, {(revoked is null ? "null" : $"now() - interval '{revoked}'")});
            insert into account.sign_in_use (sign_in_id, last_seen_at) values (@id, now() - interval '{used}');
            """,
            Cancel,
            ("id", id),
            ("user", user),
            ("team", team),
            ("hash", World.MadeUp())
        );
        return id;
    }

    /// <summary>
    /// Sign-ins of alpha's owner either side of 30 days since they ended: revoked or past their
    /// end 30 days and a minute ago, gone, each with its last use; 29 days and 59 minutes ago,
    /// kept; one unused for 61 days and not yet at its end, kept; the owner's own live one kept.
    /// Every other row of every table is as it was, and the next run finds nothing.
    /// </summary>
    [Fact]
    public async Task EachSignInGoes30DaysAfterItEndedAndNoOther()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var source = cluster.AsSuperuser();
        await using var look = await source.OpenConnectionAsync(Cancel);
        Guid[] gone =
        [
            await PlantAsync(look, alpha.User, alpha.Team, "30 days 1 minute", "60 days"),
            await PlantAsync(look, alpha.User, alpha.Team, null, "-30 days 1 minute", "31 days"),
            await PlantAsync(look, alpha.User, alpha.Team, "40 days", "-35 days", "41 days"),
        ];
        Guid[] kept =
        [
            await PlantAsync(look, alpha.User, alpha.Team, "29 days 59 minutes", "60 days"),
            await PlantAsync(look, alpha.User, alpha.Team, null, "-29 days 59 minutes", "31 days"),
            await PlantAsync(look, alpha.User, alpha.Team, null, "20 days", "61 days"),
            alpha.SignIn,
        ];
        var before = await ClearAddressTests.EveryRowAsync(look);
        Assert.All(gone, id => Assert.Equal(2, before.Count(row => row.Contains(id.ToString("D"), StringComparison.Ordinal))));

        Assert.Equal(["sign-ins ended over 30 days ago: 3 deleted, none left", "sign-ins of a team that is gone: 0 deleted, none left", "uses of a sign-in that is gone: 3 deleted, none left"], await SweepAsync());
        Assert.Equal(
            before.Where(row => !gone.Any(id => row.Contains(id.ToString("D"), StringComparison.Ordinal))),
            await ClearAddressTests.EveryRowAsync(look)
        );
        Assert.Equal(
            kept.Order(),
            (await look.ScalarAsync<Guid[]>("select array_agg(s.id order by s.id) from account.sign_in s join account.sign_in_use u on u.sign_in_id = s.id", Cancel)).Order()
        );

        Assert.Equal(["sign-ins ended over 30 days ago: 0 deleted, none left", "sign-ins of a team that is gone: 0 deleted, none left", "uses of a sign-in that is gone: 0 deleted, none left"], await SweepAsync());
    }

    /// <summary>
    /// The runner's role, sending a bare delete of its own, deletes only a sign-in ended over 30
    /// days ago: the trigger refuses it a live one, one revoked and one past its end 29 days and 59
    /// minutes ago, and one only unused, each with why. It cannot
    /// move a sign-in's times, and reads nothing of one but its id, when it was revoked and when it
    /// ends. The sign-in service's own delete, which no step sends but an account's deletion by the
    /// key's cascade, is as it was.
    /// </summary>
    [Fact]
    public async Task TheTriggerHoldsTheRunnersDeleteToSignInsEndedOver30DaysAgo()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        Guid revoked, expired, young, youngEnd, unused;
        await using (var source = cluster.AsSuperuser())
        await using (var hand = await source.OpenConnectionAsync(Cancel))
        {
            revoked = await PlantAsync(hand, alpha.User, alpha.Team, "30 days 1 minute", "60 days");
            expired = await PlantAsync(hand, alpha.User, alpha.Team, null, "-30 days 1 minute", "31 days");
            young = await PlantAsync(hand, alpha.User, alpha.Team, "29 days 59 minutes", "60 days", "31 days");
            youngEnd = await PlantAsync(hand, alpha.User, alpha.Team, null, "-29 days 59 minutes", "31 days");
            unused = await PlantAsync(hand, alpha.User, alpha.Team, null, "20 days", "61 days");
        }

        async Task<string> AsRole(string statement, Guid id, string login, string role)
        {
            await using var trying = await Holding.BeginAsync(cluster, login, role);
            try
            {
                return $"{await trying.RunAsync(statement, ("id", id))} row(s)";
            }
            catch (PostgresException refused)
            {
                return $"{refused.SqlState} {refused.MessageText}";
            }
        }

        const string Delete = "delete from account.sign_in where id = @id";
        Assert.Equal("1 row(s)", await AsRole(Delete, revoked, Logins.Jobs, SystemDatabase.Role));
        Assert.Equal("1 row(s)", await AsRole(Delete, expired, Logins.Jobs, SystemDatabase.Role));
        foreach (var id in new[] { alpha.SignIn, young, youngEnd, unused })
        {
            Assert.Equal(
                $"{PostgresErrorCodes.InsufficientPrivilege} sign-in {id}: no rule lets {SystemDatabase.Role} delete it",
                await AsRole(Delete, id, Logins.Jobs, SystemDatabase.Role)
            );
        }

        foreach (var statement in new[]
        {
            "update account.sign_in set revoked_at = now() - interval '31 days' where id = @id",
            "update account.sign_in set expires_at = now() - interval '31 days' where id = @id",
            "select user_id from account.sign_in where id = @id",
            "select credential_hash from account.sign_in where id = @id",
            "select created_at from account.sign_in where id = @id",
            "select device_name from account.sign_in where id = @id",
            "select last_seen_at from account.sign_in_use where sign_in_id = @id",
        })
        {
            Assert.StartsWith($"{PostgresErrorCodes.InsufficientPrivilege} permission denied for table ", await AsRole(statement, alpha.SignIn, Logins.Jobs, SystemDatabase.Role), StringComparison.Ordinal);
        }

        Assert.EndsWith(" row(s)", await AsRole("select id, revoked_at, expires_at from account.sign_in where id = @id", alpha.SignIn, Logins.Jobs, SystemDatabase.Role), StringComparison.Ordinal);
        Assert.Equal("1 row(s)", await AsRole(Delete, alpha.SignIn, Logins.SignIn, Roles.SignIn));
    }

    /// <summary>
    /// Nothing holds a key to a sign-in, so its deletion takes nothing else and is refused by
    /// nothing: its last use has none on purpose (0001), and a pass is the account's. A key added
    /// to it later fails here, to be weighed against the deletion.
    /// </summary>
    [Fact]
    public async Task NothingHoldsAKeyToASignIn()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            0L,
            await look.ScalarAsync<long>("select count(*) from pg_constraint where contype = 'f' and confrelid = 'account.sign_in'::regclass", Cancel)
        );
    }
}
