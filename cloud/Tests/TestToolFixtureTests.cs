namespace InfernoCloud.Tests;

// Staging's test tool (#978) as its commands run it, against the real sign-in service, web app and operator API, each
// at its own address, over a database (StagingSite).
[Collection(DatabaseCollection.Name)]
public sealed class TestToolFixtureTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    private Task<string> MembersAsync() =>
        Look<string>(
            """
            select string_agg(split_part(t.name, ' ', 2) || ' ' || m.role || ' ' || split_part(u.email, '-', 1), ', ' order by t.id, m.id)
            from team.membership m join operator.team t on t.id = m.team_id join account.user_account u on u.id = m.user_id
            where t.is_test and u.email like '%@inferno.invalid'
            """
        );

    [Fact]
    public async Task OneCommandMakesTheFixtureAndASecondRunSignsInToIt()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new StagingSite(cluster);
        const string Whole = "alpha owner owner, alpha admin admin, alpha engineer engineer, alpha driver driver, alpha viewer viewer, bravo owner viewer";

        var (exit, made) = await site.RunAsync("fixture");
        Assert.True(exit == 0, made);
        Assert.Equal(Whole, await MembersAsync());
        Assert.Equal(5L, await Look<long>("select count(*) from account.user_account"));
        Assert.Equal("6 ended", await Look<string>("select count(*) || ' ended' from account.sign_in where revoked_at is not null"));

        Assert.Equal((0, made), await site.RunAsync("fixture"));
        Assert.Equal(Whole, await MembersAsync());
        Assert.Equal("12 ended", await Look<string>("select count(*) || ' ended' from account.sign_in where revoked_at is not null"));

        // Staging removes a fixture in time; the tool says so, and makes another when asked to: twelve invitations in
        // the day, past the six that staging mails, since none of a test team's counts.
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync("delete from account.credential", Cancel);
        }

        var (gone, said) = await site.RunAsync("fixture");
        Assert.Equal(1, gone);
        Assert.Contains("fixture --new makes another", said, StringComparison.Ordinal);
        Assert.Equal(0, (await site.RunAsync("fixture", "--new")).Exit);
        Assert.Equal($"{Whole}, {Whole}", await MembersAsync());
        Assert.Empty(site.Job.Mail.Sent);
    }

    [Fact]
    public async Task AJobThatTheApprovalDidNotStartIsStartedByTheToolAndItsFailureIsSaid()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new StagingSite(cluster);
        site.Job.Fails = true;

        var (exit, said) = await site.RunAsync("make-team", "Alpha", "Ada Owner");
        var alpha = await Look<Guid>("select id from operator.operator_action");
        Assert.Equal((1, $"Action {alpha} is approved, but the job that takes it could not be started.{Environment.NewLine}"), (exit, said));
        Assert.Equal((2, 0L), (site.Job.Starts, await Look<long>("select count(*) from operator.team")));

        // The next run's own start works, and takes the action left waiting with it.
        site.StartsWhenAsked = true;
        (exit, said) = await site.RunAsync("make-team", "Bravo", "Bea Owner");
        Assert.True(exit == 0, said);
        Assert.Equal(4, site.Job.Starts);
        Assert.Equal("Alpha, Bravo", await Look<string>("select string_agg(name, ', ' order by name) from operator.team where is_test"));
    }

    [Fact]
    public async Task EachStepIsACommandAndARecoveredAccountSignsInWithItsNewPasskeyAlone()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new StagingSite(cluster);
        const string Ada = "ada@inferno.invalid";
        const string Bea = "bea@inferno.invalid";

        async Task<string> Done(params string[] args)
        {
            var (exit, said) = await site.RunAsync(args);
            Assert.True(exit == 0, said);
            return said;
        }

        await Done("make-team", "Alpha", "Ada Owner", Ada);
        await Done("enrol", Ada);
        Assert.Equal((1, $"The newest invitation held for {Ada} opens nothing: it was accepted, replaced or revoked.{Environment.NewLine}"), await site.RunAsync("enrol", Ada));
        Assert.Equal((1, $"The operator API holds no invitation link of the last day for {Bea}.{Environment.NewLine}"), await site.RunAsync("enrol", Bea));
        var alpha = await Look<Guid>("select id from operator.team");
        await Done("invite", Ada, alpha.ToString(), "driver", "Bea Driver", Bea);
        Assert.Equal((1, $"The file holds no passkey of {Bea}.{Environment.NewLine}"), await site.RunAsync("accept", Bea));
        await Done("enrol", Bea);
        Assert.Contains($"signed in to team {alpha} as driver, with a pass for a change", await Done("sign-in", Bea), StringComparison.Ordinal);

        await Done("make-team", "Bravo", "Bea Driver", Bea);
        Assert.Equal((1, $"{Bea} has an account, which accepts the invitation.{Environment.NewLine}"), await site.RunAsync("enrol", Bea));
        await Done("accept", Bea);
        var bravo = await Look<Guid>("select id from operator.team where name = 'Bravo'");
        var (unnamed, which) = await site.RunAsync("sign-in", Bea);
        Assert.Equal(1, unnamed);
        Assert.Contains($"{alpha} (driver)", which, StringComparison.Ordinal);
        Assert.Contains($"{bravo} (owner)", which, StringComparison.Ordinal);

        var before = await File.ReadAllBytesAsync(site.Users, Cancel);
        await Done("recover", Bea);
        Assert.Contains("as owner", await Done("sign-in", Bea, bravo.ToString()), StringComparison.Ordinal);
        await File.WriteAllBytesAsync(site.Users, before, Cancel);
        Assert.Equal(
            (1, $"The sign-in service answered 400 (refused), at /api/sign-in/finish.{Environment.NewLine}"),
            await site.RunAsync("sign-in", Bea, bravo.ToString())
        );

        // A test account's recoveries count for it alone, as anybody's do. Past the third the ask is answered the same,
        // and the link still held is the one used above.
        await World.PlantRecoveriesAsync(cluster, await Look<Guid>("select id from account.user_account where email = @email", ("email", Bea)), 2, Cancel);
        var (capped, why) = await site.RunAsync("recover", Bea);
        Assert.Equal(1, capped);
        Assert.StartsWith($"The newest recovery link held for {Bea} opens nothing.", why, StringComparison.Ordinal);
    }
}
