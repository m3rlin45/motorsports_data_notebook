using System.Security.Cryptography;
using InfernoCloud.Data;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The account's page and a change of its address in the data layer (#434, "The email address,
/// and recovery"; slice 5): what an ask writes, whatever its address, and what it refuses; a
/// confirmation and exactly what it changes and ends; every refusal for its own reason; a notice
/// that cannot be sent; and a recovery that ends a change asked for before it. The routes, the
/// real passkey library and the mails are <see cref="AddressChangeApiTests"/>'; the order of the
/// locks is <see cref="AddressChangeLockTests"/>'.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class AddressChangeTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string NewAddress = "new@example.com";

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    private async Task Hand(string sql, params (string, object)[] parameters)
    {
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(sql, Cancel, parameters);
    }

    private async Task<TeamOf> OneTeam(string name = "alpha")
    {
        await World.DeployAsync(cluster, Cancel);
        return await World.MakeTeamAsync(cluster, name, Cancel);
    }

    private Task<byte[]> PassAsync(TeamOf team) => World.AccountPassAsync(cluster, team.User, team.Credential, Cancel);

    private async Task<byte[]> MadeAsync(byte[] pass, string address = NewAddress)
    {
        var (asking, link) = await World.AskAddressChangeAsync(cluster, pass, address, Cancel);
        Assert.IsType<AddressAsking.Made>(asking);
        return link;
    }

    private Task<SignInStep<AddressChanged>> ConfirmAsync(byte[] pass, byte[] link, Func<AddressChanged, Task>? beforeCommit = null) =>
        World.ConfirmAddressAsync(cluster, pass, link, Cancel, beforeCommit);

    private Task<string> AddressOf(Guid user) => Look<string>("select email from account.user_account where id = @user", ("user", user));

    /// <summary>
    /// The changes there are, the account's address, and the teams' audit rows of its changes: what
    /// a refusal must leave as it found.
    /// </summary>
    private Task<string> State(Guid user) =>
        Look<string>(
            """
            select format('changes %s (%s pending, %s used, %s ended, %s without an address), address %s, recoveries open %s, events %s, teams told %s',
                (select count(*) from account.address_change),
                (select count(*) from account.address_change where used_at is null and ended_at is null),
                (select count(*) from account.address_change where used_at is not null),
                (select count(*) from account.address_change where ended_at is not null),
                (select count(*) from account.address_change where new_email is null),
                (select email from account.user_account where id = @user),
                (select count(*) from account.recovery where used_at is null and ended_at is null),
                (select count(*) from account.user_security_event where kind = 'address changed'),
                (select count(*) from team.audit_outbox where action = 'address changed' and actor_id = @user))
            """,
            ("user", user)
        );

    /// <summary>
    /// A change asked for a free address is written with it, pending; a later one ends it, so
    /// only the latest link can be confirmed.
    /// </summary>
    [Fact]
    public async Task AnAskWritesItsChangeAndOnlyTheLatestCanBeConfirmed()
    {
        var team = await OneTeam();
        var pass = await PassAsync(team);
        var first = await MadeAsync(pass);
        var second = await MadeAsync(pass, "other@example.com");

        Assert.Equal(
            "changes 2 (1 pending, 0 used, 1 ended, 0 without an address), address owner@alpha.example, recoveries open 0, events 0, teams told 0",
            await State(team.User)
        );
        var confirming = await PassAsync(team);
        Assert.Equal(
            "the link names no change of address that can be made: unknown, made, ended or expired",
            Assert.IsType<SignInStep<AddressChanged>.Refused>(await ConfirmAsync(confirming, first)).Why
        );
        Assert.IsType<SignInStep<AddressChanged>.Done>(await ConfirmAsync(confirming, second));
        Assert.Equal("other@example.com", await AddressOf(team.User));
    }

    /// <summary>
    /// An address that cannot be had (another account's, the account's own, or one a team has a
    /// pending invitation to) is asked for like a free one: the change is written, ended as it is
    /// written and with no address, and the account's pending change is ended. So neither the
    /// count nor an earlier link says whether an account has the address; and the address is
    /// written nowhere.
    /// </summary>
    [Theory]
    [InlineData("another account's")]
    [InlineData("the account's own")]
    [InlineData("an invited one")]
    public async Task AnAskForAnAddressThatCannotBeHadIsWrittenEndedAndEndsTheOneBefore(string kind)
    {
        var team = await OneTeam();
        await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            Assert.IsType<TeamMaking.Made>(
                await new SignInDatabase(database).MakeTeamAsync(
                    new NewTeam("charlie", "Owner of charlie", World.OwnerAddress("charlie"), World.MadeUp(), DateTimeOffset.UtcNow.AddDays(7)),
                    World.Unmailed,
                    Cancel
                )
            );
        }

        var taken = kind switch
        {
            "another account's" => World.OwnerAddress("bravo"),
            "the account's own" => World.OwnerAddress("alpha"),
            _ => World.OwnerAddress("charlie"),
        };
        var pass = await PassAsync(team);
        var earlier = await MadeAsync(pass);

        var (asking, link) = await World.AskAddressChangeAsync(cluster, pass, taken, Cancel);

        var unavailable = Assert.IsType<AddressAsking.Unavailable>(asking);
        Assert.Equal(team.User, unavailable.Account);
        Assert.Equal(
            "changes 2 (0 pending, 0 used, 2 ended, 1 without an address), address owner@alpha.example, recoveries open 0, events 0, teams told 0",
            await State(team.User)
        );
        Assert.Equal(0L, await Look<long>("select count(*) from account.address_change where new_email = @taken", ("taken", taken)));
        Assert.IsType<SignInStep<AddressChanged>.Refused>(await ConfirmAsync(pass, earlier));
        Assert.IsType<SignInStep<AddressChanged>.Refused>(await ConfirmAsync(pass, link));
    }

    /// <summary>
    /// An account may ask for three changes within its window, whatever their addresses: the
    /// fourth writes and ends nothing, whether the three were free, could not be had, or both.
    /// Counted from a moment after the three, it has asked for none.
    /// </summary>
    [Theory]
    [InlineData("free", "free", "free")]
    [InlineData("taken", "taken", "taken")]
    [InlineData("free", "taken", "free")]
    public async Task AnAccountAsksForAtMostThreeInItsWindowWhateverTheirAddresses(string first, string second, string third)
    {
        var team = await OneTeam();
        await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var pass = await PassAsync(team);
        var i = 0;
        foreach (var kind in new[] { first, second, third })
        {
            var address = kind == "free" ? $"free{i++}@example.com" : World.OwnerAddress("bravo");
            Assert.IsNotType<AddressAsking.AccountAtItsCap>((await World.AskAddressChangeAsync(cluster, pass, address, Cancel)).Asking);
        }

        var state = await State(team.User);
        Assert.IsType<AddressAsking.AccountAtItsCap>((await World.AskAddressChangeAsync(cluster, pass, NewAddress, Cancel)).Asking);
        Assert.IsType<AddressAsking.AccountAtItsCap>((await World.AskAddressChangeAsync(cluster, pass, World.OwnerAddress("bravo"), Cancel)).Asking);
        Assert.Equal(state, await State(team.User));

        Assert.IsType<AddressAsking.Made>(
            (await World.AskAddressChangeAsync(cluster, pass, NewAddress, Cancel, accountSince: DateTimeOffset.UtcNow.AddSeconds(1))).Asking
        );
    }

    /// <summary>
    /// An environment's day counts every account's asks together, from the start of the day it
    /// is given: past its count no account's ask writes or ends anything; from a later day's
    /// start the count is again empty.
    /// </summary>
    [Fact]
    public async Task AnEnvironmentsDayCountsEveryAccountsAsks()
    {
        var team = await OneTeam();
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await World.PlantAddressChangesAsync(cluster, bravo.User, 2, Cancel);
        var pass = await PassAsync(team);

        Assert.IsType<AddressAsking.Made>((await World.AskAddressChangeAsync(cluster, pass, NewAddress, Cancel, perDay: 3)).Asking);
        var state = await State(team.User);
        Assert.IsType<AddressAsking.EnvironmentAtItsCap>((await World.AskAddressChangeAsync(cluster, pass, "other@example.com", Cancel, perDay: 3)).Asking);
        Assert.Equal(state, await State(team.User));

        Assert.IsType<AddressAsking.Made>(
            (await World.AskAddressChangeAsync(cluster, pass, "other@example.com", Cancel, perDay: 3, dayFrom: DateTimeOffset.UtcNow.AddSeconds(1))).Asking
        );
    }

    /// <summary>
    /// Only an account's own pass (no team), unexpired, asks: an unknown pass, a team's pass and
    /// an expired one ask nothing and write nothing, and the plain read the route asks first
    /// finds no account for any of them.
    /// </summary>
    [Theory]
    [InlineData("unknown")]
    [InlineData("a team's")]
    [InlineData("expired")]
    public async Task APassThatIsNotAnAccountsLiveOneAsksNothing(string kind)
    {
        var team = await OneTeam();
        var pass = kind switch
        {
            "unknown" => World.MadeUp(),
            "expired" => await World.AccountPassAsync(cluster, team.User, team.Credential, Cancel, TimeSpan.FromSeconds(-1)),
            _ => await TeamPassAsync(team),
        };
        var before = await State(team.User);

        Assert.IsType<AddressAsking.PassEnded>((await World.AskAddressChangeAsync(cluster, pass, NewAddress, Cancel)).Asking);

        Assert.Equal(before, await State(team.User));
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        Assert.Null(await new SignInDatabase(database).AccountOfPassAsync(pass, Cancel));
        Assert.Equal(team.User, await new SignInDatabase(database).AccountOfPassAsync(await PassAsync(team), Cancel));
    }

    private async Task<byte[]> TeamPassAsync(TeamOf team)
    {
        var teamPass = World.MadeUp();
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        Assert.IsType<SignInStep<PassOfTeam>.Done>(await new SignInDatabase(database).PickTeamAsync(await PassAsync(team), team.Team, teamPass, Cancel));
        return teamPass;
    }

    /// <summary>
    /// A change confirmed: the address is the change's and verified now, the change is made and
    /// the account's other changes and open recoveries are ended (their links are in the old
    /// mailbox), the account's event holds neither address, and the step before the commit is
    /// given the old address. Signing in is unchanged; a recovery now finds the account by its new
    /// address and none by its old one.
    /// </summary>
    [Fact]
    public async Task AConfirmationChangesTheAddressAndEndsWhatTheOldMailboxHolds()
    {
        var team = await OneTeam();
        var (recovering, recovery) = await World.AskRecoveryAsync(cluster, World.OwnerAddress("alpha"), Cancel);
        Assert.IsType<RecoveryAsking.Made>(recovering);
        var link = await MadeAsync(await PassAsync(team));
        await Hand(
            "insert into account.address_change (user_id, new_email, token_hash, expires_at) values (@user, 'another@example.com', sha256('planted'), now() + interval '30 minutes')",
            ("user", team.User)
        );
        var told = new List<AddressChanged>();

        var done = Assert.IsType<SignInStep<AddressChanged>.Done>(
            await ConfirmAsync(
                await PassAsync(team),
                link,
                changed =>
                {
                    told.Add(changed);
                    return Task.CompletedTask;
                }
            )
        ).Made;

        Assert.Equal(done, Assert.Single(told));
        Assert.Equal((team.User, World.OwnerAddress("alpha")), (done.Account, done.OldAddress));
        Assert.Equal(
            "changes 2 (0 pending, 1 used, 1 ended, 0 without an address), address new@example.com, recoveries open 0, events 1, teams told 1",
            await State(team.User)
        );
        Assert.True(await Look<bool>("select email_verified_at > now() - interval '1 minute' from account.user_account where id = @user", ("user", team.User)));
        Assert.Equal(done.Change, await Look<Guid>("select id from account.address_change where used_at is not null"));
        Assert.Equal(
            $"by change {done.Change}",
            await Look<string>("select detail from account.user_security_event where kind = 'address changed' and user_id = @user", ("user", team.User))
        );
        Assert.IsType<RecoveryOpening.Refused>(await World.OpenRecoveryAsync(cluster, recovery, Cancel));

        var page = await ReadAsync(await PassAsync(team));
        Assert.Equal((NewAddress, "passkey used", "address changed"), (page.Address, page.Events[0].Kind, page.Events[1].Kind));
        Assert.IsType<RecoveryAsking.NoAccount>((await World.AskRecoveryAsync(cluster, World.OwnerAddress("alpha"), Cancel)).Asking);
        Assert.IsType<RecoveryAsking.Made>((await World.AskRecoveryAsync(cluster, NewAddress, Cancel)).Asking);
    }

    /// <summary>
    /// A confirmation writes one audit row in each team the account is a live member of, in its
    /// transaction (#433, ruling 100): the account as who acted, its membership there, and the
    /// address it had and the address it has. A team whose membership has ended is not told.
    /// </summary>
    [Fact]
    public async Task AConfirmationTellsEachTeamTheAccountIsALiveMemberOfTheOldAddressAndTheNew()
    {
        var alpha = await OneTeam();
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var charlie = await World.MakeTeamAsync(cluster, "charlie", Cancel);
        var inBravo = await World.JoinAsync(cluster, bravo.Team, alpha.User, "Alpha's owner", "driver", Cancel);
        var inCharlie = await World.JoinAsync(cluster, charlie.Team, alpha.User, "Alpha's owner", "viewer", Cancel);
        await Hand("update team.membership set ends_at = now() - interval '1 second' where id = @id", ("id", inCharlie));
        var link = await MadeAsync(await PassAsync(alpha));

        Assert.IsType<SignInStep<AddressChanged>.Done>(await ConfirmAsync(await PassAsync(alpha), link));

        Assert.Equal(
            $"""
            {alpha.Team} user {alpha.User} address changed membership {alpha.Membership}: from owner@alpha.example to {NewAddress}
            {bravo.Team} user {alpha.User} address changed membership {inBravo}: from owner@alpha.example to {NewAddress}
            """.ReplaceLineEndings("\n"),
            await Look<string>(
                """
                select string_agg(format('%s %s %s %s %s %s: %s', team_id, actor_kind, actor_id, action, target_kind, target_id, detail), e'\n' order by team_id = @alpha desc)
                from team.audit_outbox where action = 'address changed'
                """,
                ("alpha", alpha.Team)
            )
        );
    }

    private async Task<AccountPage> ReadAsync(byte[] pass, int most = SignIn.SignInApi.EventsShown)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return Assert.IsType<SignInStep<AccountPage>.Done>(await new SignInDatabase(database).ReadAccountAsync(pass, most, Cancel)).Made;
    }

    /// <summary>
    /// Each planted confirmation is refused for its own reason, and nothing changes: no address,
    /// no change made, no recovery ended, no event; the step before the commit is never run.
    /// </summary>
    [Theory]
    [InlineData("an unknown link", "the link names no change of address that can be made: unknown, made, ended or expired")]
    [InlineData("another account's link", "the link names another account's change of address")]
    [InlineData("a team's pass", "the pass is not an account's pass that is unexpired")]
    [InlineData("an expired pass", "the pass is not an account's pass that is unexpired")]
    [InlineData("an unknown pass", "the pass is not an account's pass that is unexpired")]
    [InlineData("an expired change", "the link names no change of address that can be made: unknown, made, ended or expired")]
    [InlineData("an ended change", "the link names no change of address that can be made: unknown, made, ended or expired")]
    public async Task AConfirmationIsRefusedForItsOwnReason(string planted, string why)
    {
        var team = await OneTeam();
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var link = await MadeAsync(await PassAsync(team));
        var bravosLink = await MadeAsync(await PassAsync(bravo), "bravo-new@example.com");
        Assert.IsType<RecoveryAsking.Made>((await World.AskRecoveryAsync(cluster, World.OwnerAddress("alpha"), Cancel)).Asking);
        var pass = planted switch
        {
            "a team's pass" => await TeamPassAsync(team),
            "an expired pass" => await World.AccountPassAsync(cluster, team.User, team.Credential, Cancel, TimeSpan.FromSeconds(-1)),
            "an unknown pass" => World.MadeUp(),
            _ => await PassAsync(team),
        };
        switch (planted)
        {
            case "an unknown link":
                link = World.MadeUp();
                break;
            case "another account's link":
                link = bravosLink;
                break;
            case "an expired change":
                await Hand("update account.address_change set expires_at = now() - interval '1 second' where token_hash = @link", ("link", link));
                break;
            case "an ended change":
                await Hand("update account.address_change set ended_at = now() where token_hash = @link", ("link", link));
                break;
        }

        var before = await State(team.User);
        var bravos = await State(bravo.User);
        var ran = false;

        var refused = Assert.IsType<SignInStep<AddressChanged>.Refused>(
            await ConfirmAsync(
                pass,
                link,
                _ =>
                {
                    ran = true;
                    return Task.CompletedTask;
                }
            )
        );

        Assert.Equal(why, refused.Why);
        Assert.False(ran);
        Assert.Equal(before, await State(team.User));
        Assert.Equal(bravos, await State(bravo.User));
    }

    /// <summary>
    /// A confirmation takes a pass made after the change was asked for, by the database's own
    /// times: the pass the change was asked with, and one made at the very time it was asked for,
    /// are refused for that reason and change nothing, the change left to be confirmed; one made
    /// a microsecond after it confirms it.
    /// </summary>
    [Fact]
    public async Task AConfirmationTakesAPassMadeAfterTheChangeWasAskedFor()
    {
        var team = await OneTeam();
        var asking = await PassAsync(team);
        var link = await MadeAsync(asking);
        var before = await State(team.User);
        var ran = false;
        Task Told(AddressChanged _)
        {
            ran = true;
            return Task.CompletedTask;
        }

        // A pass made now, its time then set to the change's own, or a microsecond after it.
        async Task<byte[]> MadeAtAsync(bool after)
        {
            var pass = await PassAsync(team);
            await Hand(
                "update account.page_pass set created_at = (select created_at + case when @after then interval '1 microsecond' else interval '0' end from account.address_change where token_hash = @link) where pass_hash = @pass",
                ("after", after),
                ("link", link),
                ("pass", pass)
            );
            return pass;
        }

        foreach (var pass in new[] { asking, await MadeAtAsync(false) })
        {
            Assert.Equal(
                "the pass was not made after the change was asked for: confirming takes the passkey again",
                Assert.IsType<SignInStep<AddressChanged>.Refused>(await ConfirmAsync(pass, link, Told)).Why
            );
        }

        Assert.False(ran);
        Assert.Equal(before, await State(team.User));
        Assert.IsType<SignInStep<AddressChanged>.Done>(await ConfirmAsync(await MadeAtAsync(true), link, Told));
        Assert.True(ran);
    }

    /// <summary>A link is confirmed once: confirmed again, by a new pass, it is refused and nothing changes.</summary>
    [Fact]
    public async Task ALinkIsConfirmedOnce()
    {
        var team = await OneTeam();
        var link = await MadeAsync(await PassAsync(team));
        Assert.IsType<SignInStep<AddressChanged>.Done>(await ConfirmAsync(await PassAsync(team), link));
        var state = await State(team.User);

        Assert.IsType<SignInStep<AddressChanged>.Refused>(await ConfirmAsync(await PassAsync(team), link));

        Assert.Equal(state, await State(team.User));
    }

    /// <summary>
    /// What the data layer hands up of the key on an account's address refusing a second account:
    /// the SQLSTATE and the key's name, by which a confirmation tells the race it lost, and nothing
    /// of the rows (the driver's detail names the address; neither it nor the driver's exception
    /// is carried).
    /// </summary>
    [Fact]
    public async Task TheKeyOnAnAddressIsNamedAndNothingOfTheRowsIsCarried()
    {
        var alpha = await OneTeam();
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await using var database = cluster.Service(TestCluster.Logins.SignIn);

        var refused = await Assert.ThrowsAsync<DatabaseException>(() =>
            database.InTransactionAsync(
                SignInDatabase.Role,
                async transaction =>
                {
                    await transaction.RunAsync(SignInSql.ChangeAddress, new NewAddress(alpha.User, World.OwnerAddress("bravo")));
                    return true;
                },
                Cancel
            )
        );

        Assert.Equal(("23505", "user_account_email_key"), (refused.SqlState, refused.Constraint));
        Assert.True(refused.IsUniqueViolationOf("user_account_email_key"));
        Assert.Null(refused.InnerException);
        var prefix = $"the database refused ({refused.SqlState} ";
        Assert.StartsWith(prefix, refused.Message, StringComparison.Ordinal);
        Assert.EndsWith(")", refused.Message, StringComparison.Ordinal);
        Assert.Contains("user_account_email_key", refused.Message[prefix.Length..^1], StringComparison.Ordinal);
        foreach (var value in new[] { World.OwnerAddress("bravo"), "bravo", alpha.User.ToString(), bravo.User.ToString() })
        {
            Assert.DoesNotContain(value, refused.ToString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// An address that an account took, or a team invited, after it was asked for: the change is
    /// ended and the refusal commits that, and the address is as it was.
    /// </summary>
    [Theory]
    [InlineData("an account took it")]
    [InlineData("a team invited it")]
    public async Task AnAddressTakenSinceItWasAskedForEndsTheChange(string taken)
    {
        var team = await OneTeam();
        var link = await MadeAsync(await PassAsync(team));
        if (taken == "an account took it")
        {
            await Hand("insert into account.user_account (email) values (@email)", ("email", NewAddress));
        }
        else
        {
            await using var database = cluster.Service(TestCluster.Logins.SignIn);
            Assert.IsType<TeamMaking.Made>(
                await new SignInDatabase(database).MakeTeamAsync(
                    new NewTeam("charlie", "Owner of charlie", NewAddress, World.MadeUp(), DateTimeOffset.UtcNow.AddDays(7)),
                    World.Unmailed,
                    Cancel
                )
            );
        }

        var refused = Assert.IsType<SignInStep<AddressChanged>.Refused>(await ConfirmAsync(await PassAsync(team), link));

        Assert.Equal("the address was taken since it was asked for: an account has it, or a team invited it", refused.Why);
        Assert.Equal(
            "changes 1 (0 pending, 0 used, 1 ended, 0 without an address), address owner@alpha.example, recoveries open 0, events 0, teams told 0",
            await State(team.User)
        );
    }

    /// <summary>
    /// A notice that cannot be sent (the step before the commit throws) rolls the whole back and
    /// is thrown on: the address, the change, the recovery and the events are as they were, and
    /// the same link is confirmed after.
    /// </summary>
    [Fact]
    public async Task ANoticeThatCannotBeSentLeavesEverythingAsItWas()
    {
        var team = await OneTeam();
        Assert.IsType<RecoveryAsking.Made>((await World.AskRecoveryAsync(cluster, World.OwnerAddress("alpha"), Cancel)).Asking);
        var link = await MadeAsync(await PassAsync(team));
        var before = await State(team.User);
        var pass = await PassAsync(team);

        var failed = await Assert.ThrowsAsync<InvalidOperationException>(() => ConfirmAsync(pass, link, _ => throw new InvalidOperationException("no notice")));

        Assert.Equal("no notice", failed.Message);
        Assert.Equal(before, await State(team.User));
        Assert.IsType<SignInStep<AddressChanged>.Done>(await ConfirmAsync(pass, link));
    }

    /// <summary>
    /// A recovery ends a change asked for before it: its link, confirmed after with a pass of the
    /// recovered account, is refused, and the address stays the one the recovery was mailed to.
    /// </summary>
    [Fact]
    public async Task ARecoveryEndsAChangeAskedForBeforeIt()
    {
        var team = await OneTeam();
        var link = await MadeAsync(await PassAsync(team));
        var credential = RandomNumberGenerator.GetBytes(16);
        await World.RecoverAsync(cluster, World.OwnerAddress("alpha"), credential, Cancel);
        var pass = await World.AccountPassAsync(cluster, team.User, credential, Cancel);

        Assert.Equal(
            "the link names no change of address that can be made: unknown, made, ended or expired",
            Assert.IsType<SignInStep<AddressChanged>.Refused>(await ConfirmAsync(pass, link)).Why
        );
        Assert.Equal(World.OwnerAddress("alpha"), await AddressOf(team.User));
    }

    /// <summary>
    /// The account's page: its address and its latest events, newest first, at most as many as
    /// asked for, each with its kind, its time and its detail; another account's are not among
    /// them. A team's pass, an expired pass and an unknown one read nothing.
    /// </summary>
    [Fact]
    public async Task TheAccountsPageShowsItsAddressAndItsLatestEventsNewestFirst()
    {
        var team = await OneTeam();
        await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await Hand(
            """
            insert into account.user_security_event (user_id, kind, at, detail)
            select @user, 'planted', now() - interval '1 day' + n * interval '1 minute', 'number ' || n from generate_series(1, 60) n
            """,
            ("user", team.User)
        );
        var pass = await PassAsync(team);

        var page = await ReadAsync(pass, 50);

        Assert.Equal(World.OwnerAddress("alpha"), page.Address);
        Assert.Equal(50, page.Events.Count);
        Assert.Equal(
            "passkey used, signed in, passkey used, enrolled",
            string.Join(", ", page.Events.Take(4).Select(each => each.Kind))
        );
        Assert.Equal(("planted", "number 60"), (page.Events[4].Kind, page.Events[4].Detail));
        Assert.Equal(("planted", "number 15"), (page.Events[49].Kind, page.Events[49].Detail));
        Assert.True(page.Events.Zip(page.Events.Skip(1)).All(pair => pair.First.At >= pair.Second.At));
        Assert.Equal(TimeSpan.Zero, page.Events[0].At.Offset);

        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var signIn = new SignInDatabase(database);
        foreach (var refused in new[] { await TeamPassAsync(team), World.MadeUp(), await World.AccountPassAsync(cluster, team.User, team.Credential, Cancel, TimeSpan.FromSeconds(-1)) })
        {
            Assert.Equal(
                "the pass is not an account's pass that is unexpired",
                Assert.IsType<SignInStep<AccountPage>.Refused>(await signIn.ReadAccountAsync(refused, 50, Cancel)).Why
            );
        }
    }

    /// <summary>A change of address is the account's: deleting the account deletes its changes.</summary>
    [Fact]
    public async Task AnAccountsChangesGoWithIt()
    {
        var team = await OneTeam();
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await MadeAsync(await PassAsync(team));
        await MadeAsync(await PassAsync(bravo), "bravo-new@example.com");

        await World.AsSignInAsync(cluster, connection => connection.RunAsync("delete from account.user_account where id = @user", Cancel, ("user", team.User)), Cancel);

        Assert.Equal(1L, await Look<long>("select count(*) from account.address_change"));
    }

    /// <summary>Each refused by a rule of the table of changes, whoever writes it.</summary>
    [Theory]
    [InlineData("update account.address_change set token_hash = sha224('x')", PostgresErrorCodes.CheckViolation, "address_change_token_hash_length")]
    [InlineData("update account.address_change set used_at = now(), ended_at = now()", PostgresErrorCodes.CheckViolation, "address_change_used_or_ended")]
    [InlineData("update account.address_change set new_email = null", PostgresErrorCodes.CheckViolation, "address_change_no_address_ended")]
    [InlineData("update account.address_change set new_email = 'New@example.com'", PostgresErrorCodes.CheckViolation, "address_change_new_email_lower")]
    [InlineData("update account.address_change set user_id = uuidv7()", PostgresErrorCodes.ForeignKeyViolation, "address_change_user_id_fkey")]
    [InlineData(
        "insert into account.address_change (user_id, new_email, token_hash, expires_at) select user_id, new_email, token_hash, expires_at from account.address_change",
        PostgresErrorCodes.UniqueViolation,
        "address_change_token_hash_key"
    )]
    public async Task TheChangesOwnRulesHold(string statement, string state, string constraint)
    {
        var team = await OneTeam();
        await MadeAsync(await PassAsync(team));
        await using var look = cluster.AsSuperuser();

        var refused = await Assert.ThrowsAsync<PostgresException>(() => look.RunAsync(statement, Cancel));

        Assert.Equal((state, constraint), (refused.SqlState, refused.ConstraintName));
    }
}
