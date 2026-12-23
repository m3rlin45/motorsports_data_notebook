using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using InfernoCloud.Data;
using InfernoCloud.Master;
using InfernoCloud.Schema;
using InfernoCloud.Service;
using InfernoCloud.SignIn;
using Npgsql;

namespace InfernoCloud.Tests;

public sealed class MailHoldingTests
{
    [Fact]
    public void MailIsHeldOnStagingAloneAndForTestAddressesAlone()
    {
        Assert.Null(MailHolding.For(Deployment.Production));
        Assert.Null(MailHolding.For(null));
#if DEBUG
        Assert.Null(MailHolding.For(Deployment.Local));
#endif
        var holding = Assert.IsType<MailHolding>(MailHolding.For(Deployment.Staging));
        Assert.True(holding.Takes("val@inferno.invalid"));
        Assert.False(holding.Takes("val@example.com"));
    }
}

// Mail held for test addresses (#977): by the sign-in service's routes on staging, read back by the master tool's.
[Collection(DatabaseCollection.Name)]
public sealed class HeldMailTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Invited = "val@inferno.invalid";

    private const string NewAddress = "new@inferno.invalid";

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    private async Task HandAsync(string sql, params (string, object)[] parameters)
    {
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(sql, Cancel, parameters);
    }

    private async Task<string> PassAsync(Guid user, Guid? team)
    {
        var pass = Secret.New();
        await HandAsync(
            "insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@user, @team, @hash, now() + interval '5 minutes')",
            ("user", user),
            ("team", team is { } given ? given : (object)DBNull.Value),
            ("hash", pass.Hash)
        );
        return pass.Text;
    }

    private static string InviteBody(string pass, string address) =>
        new JsonObject { ["pass"] = pass, ["role"] = "viewer", ["address"] = address, ["name"] = "Val Viewer", ["person"] = null }.ToJsonString();

    private static string RecoveryBody(string address) => new JsonObject { ["address"] = address }.ToJsonString();

    private static string HeldBody(string email, string kind) => new JsonObject { ["email"] = email, ["kind"] = kind }.ToJsonString();

    private static async Task<string> HeldLinkAsync(MasterSite master, string session, string email, string kind)
    {
        var answer = await master.PostAsync(MasterApi.HeldLinkRoute, HeldBody(email, kind), session);
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        return answer.Json.GetProperty("link").GetString()!;
    }

    private static string HashOf(string token) => Convert.ToHexStringLower(SHA256.HashData(Base64Url.DecodeFromChars(token)));

    private Task PlantAsync(string kind, string address, string link, string ago) =>
        HandAsync(
            "insert into operator.held_mail (kind, address, link, created_at) values (@kind, @address, @link, now() - cast(@ago as interval))",
            ("kind", kind),
            ("address", address),
            ("link", link),
            ("ago", ago)
        );

    private static void NoneLogged(IEnumerable<string> lines, params string[] secrets) =>
        Assert.DoesNotContain(lines, line => secrets.Any(secret => line.Contains(secret, StringComparison.OrdinalIgnoreCase)));

    [Fact]
    public async Task ATestTeamsLinksAreHeldAndReadByTheOperatorAndNothingIsSent()
    {
        await World.DeployAsync(cluster, Cancel);
        var tango = await TestTeamTests.MakeTestTeamAsync(cluster);
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using var site = new SignInSite(cluster, clock: clock);
        await using var master = new MasterSite(cluster);
        var session = (await master.PostAsync(MasterApi.SignInRoute)).Session!;

        var invited = await site.PostAsync(SignInApi.InviteMemberPath, InviteBody(await PassAsync(tango.User, tango.Team), Invited));
        Assert.Equal((HttpStatusCode.OK, """{"invited":true}"""), (invited.Status, invited.Body));
        var invitation = await HeldLinkAsync(master, session, Invited, HeldMail.Invitation);
        var opens = $"{Deployment.Staging.WebOrigin}/invited#{tango.Team:D}.";
        Assert.StartsWith(opens, invitation, StringComparison.Ordinal);
        Assert.Equal(HashOf(invitation[opens.Length..]), await Look<string>("select encode(token_hash, 'hex') from team.invitation where email = @email", ("email", Invited)));

        var recovering = await AddressChangeApiTests.PostAskAsync(site, clock, SignInApi.AskRecoveryPath, RecoveryBody(TestTeamTests.TestOwner));
        Assert.Equal((HttpStatusCode.OK, "{}"), (recovering.Status, recovering.Body));
        var recovery = await HeldLinkAsync(master, session, TestTeamTests.TestOwner, HeldMail.Recovery);
        opens = $"{Deployment.Staging.SignInOrigin}/recovery#";
        Assert.StartsWith(opens, recovery, StringComparison.Ordinal);
        Assert.Equal(HashOf(recovery[opens.Length..]), await Look<string>("select encode(token_hash, 'hex') from account.recovery"));

        var pass = await PassAsync(tango.User, null);
        var asked = await AddressChangeApiTests.PostAskAsync(
            site,
            clock,
            SignInApi.AskAddressPath,
            new JsonObject { ["pass"] = pass, ["address"] = NewAddress }.ToJsonString()
        );
        Assert.Equal((HttpStatusCode.OK, "{}"), (asked.Status, asked.Body));
        var change = await HeldLinkAsync(master, session, NewAddress, HeldMail.AddressChange);
        opens = $"{Deployment.Staging.SignInOrigin}/address#";
        Assert.StartsWith(opens, change, StringComparison.Ordinal);

        // The link confirms the change, under a pass made since. The notice to the old address has no link: it is neither
        // sent nor held.
        var confirmed = await site.PostAsync(SignInApi.ConfirmAddressPath, new JsonObject { ["pass"] = await PassAsync(tango.User, null), ["token"] = change[opens.Length..] }.ToJsonString());
        Assert.Equal((HttpStatusCode.OK, """{"changed":true}"""), (confirmed.Status, confirmed.Body));

        Assert.Empty(((RecordingMail)site.Mail).Sent);
        Assert.Equal(3L, await Look<long>("select count(*) from operator.held_mail"));
        string[] secrets = ["@inferno.invalid", .. new[] { invitation, recovery, change }.Select(link => link[(link.IndexOf('#', StringComparison.Ordinal) + 1)..])];
        NoneLogged(site.Log.Lines, secrets);
        NoneLogged(master.Log.Lines, secrets);
    }

    [Fact]
    public async Task AnotherTeamsMailIsSentAndNotHeld()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using var site = new SignInSite(cluster, clock: clock);

        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(SignInApi.InviteMemberPath, InviteBody(await PassAsync(alpha.User, alpha.Team), "val@example.com"))).Status);
        await AddressChangeApiTests.PostAskAsync(site, clock, SignInApi.AskRecoveryPath, RecoveryBody(World.OwnerAddress("alpha")));

        Assert.Equal(["val@example.com", World.OwnerAddress("alpha")], ((RecordingMail)site.Mail).Sent.Select(sent => sent.Recipient));
        Assert.Equal(0L, await Look<long>("select count(*) from operator.held_mail"));
    }

    // The hold refused by the database: an invitation goes with it, being of its transaction; a recovery stays, as one
    // whose mail failed does, and its asker is told nothing.
    [Fact]
    public async Task AnInvitationWhoseLinkCannotBeHeldIsNotMade()
    {
        await World.DeployAsync(cluster, Cancel);
        var tango = await TestTeamTests.MakeTestTeamAsync(cluster);
        await HandAsync($"revoke insert (link) on operator.held_mail from {Roles.SignIn}");
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        using var log = new EveryLogLine();
        await using var site = new SignInSite(cluster, more: log.Add, clock: clock);

        Assert.Equal(
            HttpStatusCode.ServiceUnavailable,
            (await site.PostAsync(SignInApi.InviteMemberPath, InviteBody(await PassAsync(tango.User, tango.Team), Invited))).Status
        );
        Assert.Equal(0L, await Look<long>("select count(*) from team.invitation where email is not null"));

        var asked = await AddressChangeApiTests.PostAskAsync(site, clock, SignInApi.AskRecoveryPath, RecoveryBody(TestTeamTests.TestOwner));
        Assert.Equal((HttpStatusCode.OK, "{}"), (asked.Status, asked.Body));
        Assert.Equal(1L, await Look<long>("select count(*) from account.recovery"));
        Assert.Equal(
            2,
            log.Lines.Count(line => line.Category == "InfernoCloud.SignIn.Api" && line.Message.Contains("42501 permission denied for table held_mail", StringComparison.Ordinal))
        );
        NoneLogged(log.Lines.Select(line => line.Message), "@inferno.invalid", "/invited#", "/recovery#");
    }

    // PostgreSQL quotes the row a check or a "not null" refuses, in the error's detail and in the server's log. Every
    // refusal of a held row is made to happen, and none holds the link or the address; the last, with the trigger that
    // refuses first taken away, does, which shows that the test would see it.
    [Fact]
    public async Task NoRefusalOfAHeldRowHoldsItsLink()
    {
        await World.DeployAsync(cluster, Cancel);
        const string Link = "https://example.com/recovery#planted-link";
        const string Address = "planted@inferno.invalid";
        const string Outside = "planted@example.com";
        const string Insert = "insert into operator.held_mail (kind, address, link) values (@kind, @address, @link)";
        await using var look = cluster.AsSuperuser();
        var from = await ServerLogEndAsync(look);

        var refusals = new List<string>();
        await using var signIn = cluster.As(TestCluster.Logins.SignIn, errorDetail: true);
        async Task<PostgresException> RefusedAsync(NpgsqlDataSource source, string? role, string sql, string? kind, string? address, string? link)
        {
            await using var connection = await source.OpenConnectionAsync(Cancel);
            await using var transaction = await connection.BeginTransactionAsync(Cancel);
            if (role is not null)
            {
                await connection.RunAsync($"set local role {role}", Cancel);
            }

            return await Assert.ThrowsAsync<PostgresException>(() =>
                connection.RunAsync(sql, Cancel, ("kind", (object?)kind ?? DBNull.Value), ("address", (object?)address ?? DBNull.Value), ("link", (object?)link ?? DBNull.Value))
            );
        }

        static string Whole(PostgresException refused) =>
            string.Join(" | ", refused.ToString(), refused.MessageText, refused.Detail, refused.Hint, refused.Where, refused.InternalQuery);

        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        foreach (
            var (kind, address, link) in new (string?, string?, string?)[]
            {
                (null, Address, Link),
                (HeldMail.Recovery, null, Link),
                (HeldMail.Recovery, Address, null),
                ("notice", Address, Link),
                (HeldMail.Recovery, Outside, Link),
                (HeldMail.Recovery, "planted@sub.inferno.invalid", Link),
            }
        )
        {
            foreach (var (source, role) in new[] { (signIn, Roles.SignIn), (look, null) })
            {
                var refused = await RefusedAsync(source, role, Insert, kind, address, link);
                Assert.Equal((PostgresErrorCodes.CheckViolation, null), (refused.SqlState, refused.ConstraintName));
                refusals.Add(Whole(refused));
            }

            refusals.Add((await Assert.ThrowsAsync<DatabaseException>(() => new SignInDatabase(database).HoldMailAsync(kind!, address!, link!, Cancel))).ToString());
        }

        // The columns the database gives where a statement does not, one of which the service's role may not write, and
        // a key that is taken.
        foreach (
            var (source, role, column, state) in new[]
            {
                (signIn, Roles.SignIn, "id", PostgresErrorCodes.CheckViolation),
                (look, null, "created_at", PostgresErrorCodes.CheckViolation),
                (signIn, Roles.SignIn, "created_at", PostgresErrorCodes.InsufficientPrivilege),
            }
        )
        {
            var refused = await RefusedAsync(
                source,
                role,
                $"insert into operator.held_mail (kind, address, link, {column}) values (@kind, @address, @link, null)",
                HeldMail.Recovery,
                Address,
                Link
            );
            Assert.Equal(state, refused.SqlState);
            refusals.Add(Whole(refused));
        }

        const string Twice = """
            insert into operator.held_mail (id, kind, address, link)
            select '00000000-0000-7000-8000-000000000001', @kind, @address, @link from generate_series(1, 2)
            """;
        var taken = await RefusedAsync(look, null, Twice, HeldMail.Recovery, Address, Link);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, taken.SqlState);
        refusals.Add(Whole(taken));

        string[] secrets = ["planted-link", "planted@"];
        Assert.DoesNotContain(refusals, said => secrets.Any(secret => said.Contains(secret, StringComparison.Ordinal)));
        var logged = await ServerLogAsync(look, from);
        if (logged is not null)
        {
            Assert.Contains("only a link to an address under inferno.invalid is held", logged, StringComparison.Ordinal);
            Assert.DoesNotContain(secrets, secret => logged.Contains(secret, StringComparison.Ordinal));
        }

        await look.RunAsync("alter table operator.held_mail disable trigger held_mail_test_address", Cancel);
        await using var detailed = cluster.As(TestCluster.Logins.SignIn, errorDetail: true);
        var quoted = await RefusedAsync(detailed, Roles.SignIn, Insert, null, Address, Link);
        Assert.Equal(PostgresErrorCodes.NotNullViolation, quoted.SqlState);
        Assert.Contains("planted-link", quoted.Detail, StringComparison.Ordinal);
        if (logged is not null)
        {
            Assert.Contains("planted-link", await ServerLogAsync(look, from), StringComparison.Ordinal);
        }
    }

    // The server's log, where the server is the one `postgres.sh` starts, which writes it beside its data; null where
    // it is another (CI's container writes to its own output), and the error with its detail stands for it there.
    private const string LogFile = "current_setting('data_directory') || '/server.log'";

    private static async Task<long> ServerLogEndAsync(NpgsqlDataSource look) =>
        await look.ScalarAsync<long>($"select coalesce((select size from pg_stat_file({LogFile}, true)), -1)", Cancel);

    private static async Task<string?> ServerLogAsync(NpgsqlDataSource look, long from) =>
        from < 0 ? null : await look.ScalarAsync<string>($"select pg_read_file({LogFile}, @from, 100000000)", Cancel, ("from", from));

    [Fact]
    public async Task TheSignInServiceWritesHeldMailTheMasterToolReadsItAndNoOtherRoleHasARightToIt()
    {
        await World.DeployAsync(cluster, Cancel);
        Assert.Equal(
            "guard_owner DELETE, guard_owner SELECT created_at, master_role SELECT, signin_role INSERT address, signin_role INSERT id, signin_role INSERT kind, signin_role INSERT link",
            await Look<string>(
                """
                select string_agg(line, ', ' order by line collate "C") from (
                    select format('%s %s', a.grantee::regrole, a.privilege_type) as line
                    from pg_class c cross join lateral aclexplode(c.relacl) a
                    where c.oid = 'operator.held_mail'::regclass and a.grantee <> c.relowner
                    union all
                    select format('%s %s %s', a.grantee::regrole, a.privilege_type, t.attname)
                    from pg_attribute t cross join lateral aclexplode(t.attacl) a where t.attrelid = 'operator.held_mail'::regclass
                ) rights
                """
            )
        );
    }

    [Fact]
    public async Task TheRouteAnswersTheNewestLiveLinkOfATestAddressAndRefusesTheRest()
    {
        await World.DeployAsync(cluster, Cancel);
        await PlantAsync(HeldMail.Recovery, Invited, "older", "2 hours");
        await PlantAsync(HeldMail.Recovery, Invited, "newest", "1 hour");
        await PlantAsync(HeldMail.Invitation, Invited, "another kind", "1 minute");
        await PlantAsync(HeldMail.Recovery, NewAddress, "another address", "1 minute");
        await PlantAsync(HeldMail.Invitation, NewAddress, "a day old", "1 day 1 minute");
        await PlantAsync(HeldMail.AddressChange, NewAddress, "nearly a day old", "23 hours 59 minutes");
        await using var site = new MasterSite(cluster);
        var session = (await site.PostAsync(MasterApi.SignInRoute)).Session!;

        Assert.Equal("newest", await HeldLinkAsync(site, session, "Val@Inferno.INVALID", HeldMail.Recovery));
        Assert.Equal("nearly a day old", await HeldLinkAsync(site, session, NewAddress, HeldMail.AddressChange));
        foreach (
            var body in new[]
            {
                HeldBody(NewAddress, HeldMail.Invitation),
                HeldBody("nobody@inferno.invalid", HeldMail.Recovery),
                HeldBody("val@example.com", HeldMail.Recovery),
                HeldBody("val@sub.inferno.invalid", HeldMail.Recovery),
                HeldBody(Invited, "notice"),
                "{}",
            }
        )
        {
            var refused = await site.PostAsync(MasterApi.HeldLinkRoute, body, session);
            Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (refused.Status, refused.Body));
        }

        foreach (var given in new[] { null, Secret.New().Text })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await site.PostAsync(MasterApi.HeldLinkRoute, HeldBody(Invited, HeldMail.Recovery), given)).Status);
        }

        NoneLogged(site.Log.Lines, "inferno.invalid", "val@", "newest", "day old");
    }

    [Fact]
    public async Task AHeldLinkGoesAtADaysAge()
    {
        await World.DeployAsync(cluster, Cancel);
        await PlantAsync(HeldMail.Recovery, Invited, "gone", "1 day 1 minute");
        await PlantAsync(HeldMail.Recovery, Invited, "kept", "23 hours 59 minutes");
        Assert.Equal(1L, await Look<long>("select guard.operator_forget()::bigint"));
        Assert.Equal("kept", await Look<string>("select string_agg(link, ', ') from operator.held_mail"));
    }

    // A test team's owner has accepted, so that their invitation has no address: it is the team's flag that leaves it out.
    [Fact]
    public async Task HeldMailLeavesTheEnvironmentsCeilingsAlone()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var tango = await TestTeamTests.MakeTestTeamAsync(cluster);
        await using var site = new SignInSite(cluster);
        var tangos = await PassAsync(tango.User, tango.Team);
        for (var each = 0; each < MailDay.Staging.Invitations; each++)
        {
            Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(SignInApi.InviteMemberPath, InviteBody(tangos, $"val{each}@inferno.invalid"))).Status);
        }

        // The one real invitation so far is alpha's owner's.
        var alphas = await PassAsync(alpha.User, alpha.Team);
        for (var each = 1; each < MailDay.Staging.Invitations; each++)
        {
            Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(SignInApi.InviteMemberPath, InviteBody(alphas, $"val{each}@example.com"))).Status);
        }

        Assert.NotEqual(HttpStatusCode.OK, (await site.PostAsync(SignInApi.InviteMemberPath, InviteBody(alphas, "last@example.com"))).Status);

        await World.PlantRecoveriesAsync(cluster, tango.User, 5, Cancel);
        Assert.IsType<RecoveryAsking.Made>((await World.AskRecoveryAsync(cluster, World.OwnerAddress("alpha"), Cancel, perDay: 1, perDayAtMost: 1)).Asking);

        await World.PlantAddressChangesAsync(cluster, tango.User, 5, Cancel);
        var pass = await World.AccountPassAsync(cluster, alpha.User, alpha.Credential, Cancel);
        Assert.IsType<AddressAsking.Made>((await World.AskAddressChangeAsync(cluster, pass, "ada@example.com", Cancel, perDay: 1)).Asking);
        Assert.IsNotType<AddressAsking.Made>((await World.AskAddressChangeAsync(cluster, pass, "eve@example.com", Cancel, perDay: 1)).Asking);
    }
}
