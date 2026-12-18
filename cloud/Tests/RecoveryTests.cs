using System.Security.Cryptography;
using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// Recovery by email in the data layer (#434, "The email address, and recovery"; slice 5): what an
/// ask writes and what it refuses, a link opened, a recovery finished and exactly what it leaves,
/// and every planted answer refused for its own reason. The passkey library is stood in for (the
/// routes and the real library are <see cref="RecoveryApiTests"/>'s); the order of the locks is
/// <see cref="RecoveryLockTests"/>'.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class RecoveryTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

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

    private static RecoveryAsking.Made Made((RecoveryAsking Asking, byte[] Link) asked) => Assert.IsType<RecoveryAsking.Made>(asked.Asking);

    private async Task<(byte[] Link, Guid Ceremony)> OpenedAsync(string address)
    {
        var (asking, link) = await World.AskRecoveryAsync(cluster, address, Cancel);
        Assert.IsType<RecoveryAsking.Made>(asking);
        return (link, Assert.IsType<RecoveryOpening.Opened>(await World.OpenRecoveryAsync(cluster, link, Cancel)).Ceremony);
    }

    /// <summary>The recoveries, ceremonies, passkeys and live sign-ins there are: what a refusal must leave as it found.</summary>
    private Task<string> State() =>
        Look<string>(
            """
            select format('recoveries %s (%s used, %s ended), ceremonies %s (%s used), passkeys %s, passes %s, live sign-ins %s, events %s',
                (select count(*) from account.recovery), (select count(*) from account.recovery where used_at is not null),
                (select count(*) from account.recovery where ended_at is not null),
                (select count(*) from account.webauthn_ceremony), (select count(*) from account.webauthn_ceremony where used_at is not null),
                (select count(*) from account.credential), (select count(*) from account.page_pass),
                (select count(*) from account.sign_in where revoked_at is null), (select count(*) from account.user_security_event))
            """
        );

    /// <summary>What a recovery changes of the accounts: what a refusal after the ceremony is used must leave as it found.</summary>
    private Task<string> Kept() =>
        Look<string>(
            """
            select format('recoveries used %s, passkeys %s, passes %s, live sign-ins %s, events %s',
                (select count(*) from account.recovery where used_at is not null), (select count(*) from account.credential),
                (select count(*) from account.page_pass), (select count(*) from account.sign_in where revoked_at is null),
                (select count(*) from account.user_security_event))
            """
        );

    private Task<bool> Spent(Guid ceremony) => Look<bool>("select used_at is not null from account.webauthn_ceremony where id = @id", ("id", ceremony));

    /// <summary>
    /// An address no account has, and an account whose address was never verified (one not
    /// enrolled by an invitation), are asked for and nothing is written.
    /// </summary>
    [Fact]
    public async Task AnAskWritesNothingWhereNoAccountMayBeRecovered()
    {
        var team = await OneTeam();
        var (_, member) = await World.AddMemberAsync(cluster, team, "A driver", "driver", Cancel);
        var before = await State();

        Assert.IsType<RecoveryAsking.NoAccount>((await World.AskRecoveryAsync(cluster, "nobody@example.com", Cancel)).Asking);
        Assert.IsType<RecoveryAsking.NoAccount>((await World.AskRecoveryAsync(cluster, $"member@{member:N}.example", Cancel)).Asking);

        Assert.Equal(before, await State());
    }

    /// <summary>
    /// An account is mailed at most three links within its window (#434: "3 per address per
    /// day"), each new one ending those before it, so only the latest opens; the fourth writes
    /// nothing; a link made after the window counts nothing before it.
    /// </summary>
    [Fact]
    public async Task AnAccountHasAtMostThreeLinksInItsWindowAndOnlyTheLatestOpens()
    {
        await OneTeam();
        var address = World.OwnerAddress("alpha");
        var links = new List<byte[]>();
        for (var i = 0; i < SignIn.Recovery.PerAddress; i++)
        {
            var asked = await World.AskRecoveryAsync(cluster, address, Cancel);
            Made(asked);
            links.Add(asked.Link);
        }

        var state = await State();
        Assert.StartsWith("recoveries 3 (0 used, 2 ended), ceremonies 2 ", state);
        Assert.IsType<RecoveryAsking.AccountAtItsCap>((await World.AskRecoveryAsync(cluster, address, Cancel)).Asking);
        Assert.Equal(state, await State());

        Assert.IsType<RecoveryOpening.Refused>(await World.OpenRecoveryAsync(cluster, links[0], Cancel));
        Assert.IsType<RecoveryOpening.Refused>(await World.OpenRecoveryAsync(cluster, links[1], Cancel));
        Assert.Equal(address, Assert.IsType<RecoveryOpening.Opened>(await World.OpenRecoveryAsync(cluster, links[2], Cancel)).Address);

        // Counted from a moment after the three, the account has had none.
        Made(await World.AskRecoveryAsync(cluster, address, Cancel, accountSince: DateTimeOffset.UtcNow.AddSeconds(1)));
    }

    /// <summary>
    /// An environment's day has two counts, every account's links together, from the start of the
    /// day it is given: past the lower, an address's first link of its window is still made and
    /// its second or third is not; past the higher, none is. Refused, nothing is written.
    /// </summary>
    [Fact]
    public async Task AnAddresssFirstLinkPassesTheDaysCountUpToItsMost()
    {
        await OneTeam();
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var charlie = await World.MakeTeamAsync(cluster, "charlie", Cancel);
        await World.MakeTeamAsync(cluster, "delta", Cancel);

        // The lower count made today by asks again, charlie's one of them.
        await World.PlantRecoveriesAsync(cluster, bravo.User, SignIn.MailDay.Production.Recoveries - 1, Cancel);
        await World.PlantRecoveriesAsync(cluster, charlie.User, 1, Cancel);

        // An address with none in its window still has its link; one with a link has no other.
        Made(await World.AskRecoveryAsync(cluster, World.OwnerAddress("alpha"), Cancel));
        var state = await State();
        Assert.Equal(new RecoveryAsking.EnvironmentAtItsCap(First: false), (await World.AskRecoveryAsync(cluster, World.OwnerAddress("charlie"), Cancel)).Asking);
        Assert.Equal(state, await State());

        // At the higher count, an address's first is refused too.
        await World.PlantRecoveriesAsync(cluster, bravo.User, SignIn.MailDay.Production.RecoveriesAtMost - SignIn.MailDay.Production.Recoveries - 1, Cancel);
        Assert.Equal(SignIn.MailDay.Production.RecoveriesAtMost, await Look<long>("select count(*) from account.recovery"));
        state = await State();
        Assert.Equal(new RecoveryAsking.EnvironmentAtItsCap(First: true), (await World.AskRecoveryAsync(cluster, World.OwnerAddress("delta"), Cancel)).Asking);
        Assert.Equal(state, await State());

        // A day that starts after them has had none.
        Made(await World.AskRecoveryAsync(cluster, World.OwnerAddress("charlie"), Cancel, dayFrom: DateTimeOffset.UtcNow.AddSeconds(1)));
    }

    /// <summary>
    /// Asks for one account at once are counted one after the other: the account's row is held
    /// as it is found, so no two find it under its count together.
    /// </summary>
    [Fact]
    public async Task AsksForOneAccountAtOnceAreCountedOneAfterTheOther()
    {
        await OneTeam();

        var asked = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => World.AskRecoveryAsync(cluster, World.OwnerAddress("alpha"), Cancel)));

        Assert.Equal(
            ["AccountAtItsCap", "AccountAtItsCap", "AccountAtItsCap", "Made", "Made", "Made"],
            asked.Select(one => one.Asking.GetType().Name).Order(StringComparer.Ordinal)
        );
        Assert.StartsWith("recoveries 3 (0 used, 2 ended)", await State());
    }

    /// <summary>
    /// A good link opens a registration ceremony bound to its recovery and to nothing else, and
    /// answers the account's address; a link that is unknown, ended by a later one, expired or
    /// used opens nothing and writes nothing.
    /// </summary>
    [Fact]
    public async Task AGoodLinkOpensACeremonyBoundToItsRecoveryAndNoOtherOpensAnything()
    {
        var team = await OneTeam();
        var address = World.OwnerAddress("alpha");
        var first = await World.AskRecoveryAsync(cluster, address, Cancel);
        Made(first);
        var (asking, link) = await World.AskRecoveryAsync(cluster, address, Cancel);
        var made = Assert.IsType<RecoveryAsking.Made>(asking);

        var opened = Assert.IsType<RecoveryOpening.Opened>(await World.OpenRecoveryAsync(cluster, link, Cancel));
        Assert.Equal((address, made.Account), (opened.Address, team.User));
        Assert.Equal(
            $"recovery, unused, no team, no invitation, recovery {made.Recovery}",
            await Look<string>(
                """
                select format('%s, %s, %s, %s, recovery %s', kind, case when used_at is null then 'unused' end,
                    coalesce(team_id::text, 'no team'), coalesce(invitation_id::text, 'no invitation'), recovery_id)
                from account.webauthn_ceremony where id = @id
                """,
                ("id", opened.Ceremony)
            )
        );

        var state = await State();
        Assert.IsType<RecoveryOpening.Refused>(await World.OpenRecoveryAsync(cluster, World.MadeUp(), Cancel));
        Assert.IsType<RecoveryOpening.Refused>(await World.OpenRecoveryAsync(cluster, first.Link, Cancel));
        await Hand("update account.recovery set expires_at = now() - interval '1 second' where id = @id", ("id", made.Recovery));
        Assert.IsType<RecoveryOpening.Refused>(await World.OpenRecoveryAsync(cluster, link, Cancel));
        Assert.Equal(state, await State());

        await Hand("update account.recovery set expires_at = now() + interval '30 minutes' where id = @id", ("id", made.Recovery));
        Assert.IsType<SignInStep<Recovered>.Done>(await World.FinishRecoveryAsync(cluster, link, opened.Ceremony, RandomNumberGenerator.GetBytes(16), Cancel));
        Assert.IsType<RecoveryOpening.Refused>(await World.OpenRecoveryAsync(cluster, link, Cancel));
    }

    /// <summary>
    /// A recovery finished replaces every passkey of the account with the new one, in the first
    /// place, and ends whatever was made before it that could let anyone in: every pass deleted,
    /// every code not yet redeemed used, every sign-in revoked, so the guard refuses the old
    /// session's token at once. The account's event and one audit row in each team it is a live
    /// member of (not one whose membership ended) say so. The old passkey signs in no more, the
    /// new one does, and a pass, a team's pass or a code made before is refused at its next step.
    /// </summary>
    [Fact]
    public async Task ARecoveryReplacesEveryPasskeyAndEndsEverythingMadeBeforeIt()
    {
        var alpha = await OneTeam();
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var charlie = await World.MakeTeamAsync(cluster, "charlie", Cancel);
        var inBravo = await World.JoinAsync(cluster, bravo.Team, alpha.User, "Alpha's owner", "driver", Cancel);
        var inCharlie = await World.JoinAsync(cluster, charlie.Team, alpha.User, "Alpha's owner", "viewer", Cancel);
        await Hand("update team.membership set ends_at = now() - interval '1 second' where id = @id", ("id", inCharlie));
        var second = RandomNumberGenerator.GetBytes(16);
        await World.AsSignInAsync(
            cluster,
            connection =>
                connection.RunAsync(
                    """
                    insert into account.credential (user_id, place, credential_id, public_key, sign_count, is_backup_eligible)
                    values (@user, 2, @credential, '\x00', 0, true)
                    """,
                    Cancel,
                    ("user", alpha.User),
                    ("credential", second)
                ),
            Cancel
        );
        var bravoSignIn = await World.SignInAsync(cluster, bravo.Team, alpha.User, Cancel);
        var (pass, teamPass, code, challenge) = await PartWayAsync(cluster, alpha, 2);
        await World.SignInAsync(cluster, bravo.Team, bravo.User, Cancel);

        var credential = RandomNumberGenerator.GetBytes(16);
        var recovered = await World.RecoverAsync(cluster, World.OwnerAddress("alpha"), credential, Cancel);

        Assert.Equal((alpha.User, 2, 5, 1, 2, 2), (recovered.Account, recovered.PasskeysRemoved, recovered.PassesRemoved, recovered.CodesEnded, recovered.SignInsEnded, recovered.TeamsTold));
        Assert.Equal(
            $"{recovered.Credential} place 1, id {Convert.ToHexStringLower(credential)}, count 0",
            await Look<string>(
                "select string_agg(format('%s place %s, id %s, count %s', id, place, encode(credential_id, 'hex'), sign_count), '; ') from account.credential where user_id = @user",
                ("user", alpha.User)
            )
        );
        Assert.Equal(
            "passes 0, codes unused 0, sign-ins live 0",
            await Look<string>(
                """
                select format('passes %s, codes unused %s, sign-ins live %s',
                    (select count(*) from account.page_pass where user_id = @user),
                    (select count(*) from account.auth_code where user_id = @user and used_at is null),
                    (select count(*) from account.sign_in where user_id = @user and revoked_at is null))
                """,
                ("user", alpha.User)
            )
        );

        // Another account's are untouched.
        Assert.Equal(
            "passkeys 1, sign-ins live 2",
            await Look<string>(
                """
                select format('passkeys %s, sign-ins live %s', (select count(*) from account.credential where user_id = @user),
                    (select count(*) from account.sign_in where user_id = @user and revoked_at is null))
                """,
                ("user", bravo.User)
            )
        );

        // The guard refuses the sessions at once.
        foreach (var hash in new[] { alpha.Hash, bravoSignIn })
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() =>
                World.AsServerAsync(cluster, hash, connection => connection.ScalarAsync<Guid>("select guard.team_id()", Cancel), Cancel)
            );
            Assert.Equal(("28000", "guard: refused"), (refused.SqlState, refused.MessageText));
        }

        var detail = $"by recovery {recovered.Recovery}: passkey {recovered.Credential} saved, 2 passkeys and 5 passes removed, 1 codes and 2 sign-ins ended";
        Assert.Equal(
            $"{alpha.User} recovered: {detail}",
            await Look<string>("select format('%s %s: %s', user_id, kind, detail) from account.user_security_event where kind = 'recovered'")
        );
        // A team is told how, and nothing of the account's other teams.
        Assert.Equal(
            $"""
            {alpha.Team} user {alpha.User} account recovered membership {alpha.Membership}: by email
            {bravo.Team} user {alpha.User} account recovered membership {inBravo}: by email
            """,
            await Look<string>(
                """
                select string_agg(format('%s %s %s %s %s %s: %s', team_id, actor_kind, actor_id, action, target_kind, target_id, detail), e'\n' order by team_id = @alpha desc)
                from team.audit_outbox where action = 'account recovered'
                """,
                ("alpha", alpha.Team)
            )
        );
        Assert.Equal(
            "used, ended 0",
            await Look<string>(
                "select format('%s, ended %s', (select string_agg(case when used_at is not null then 'used' end, ',') from account.recovery), (select count(*) from account.recovery where ended_at is not null))"
            )
        );

        // The old passkeys sign in no more; the new one does.
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            var signIn = new SignInDatabase(database);
            foreach (var old in new[] { alpha.Credential, second })
            {
                Assert.IsType<SignInStep<SignedIn>.Refused>(await FinishSignInAsync(signIn, alpha.User, old, 3));
            }

            Assert.IsType<SignInStep<SignedIn>.Done>(await FinishSignInAsync(signIn, alpha.User, credential, 0));

            // What was made before is refused at its next step.
            Assert.IsType<SignInStep<PassOfTeam>.Refused>(await signIn.PickTeamAsync(pass, alpha.Team, World.MadeUp(), Cancel));
            Assert.IsType<SignInStep<PassOfTeam>.Refused>(
                await signIn.MakeCodeAsync(teamPass, new CodeToMake(World.MadeUp(), challenge, DateTimeOffset.UtcNow.AddSeconds(60)), Cancel)
            );
            Assert.IsType<SignInStep<SignInMade>.Refused>(
                await signIn.RedeemCodeAsync(code, challenge, new SessionToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddDays(90)), Cancel)
            );
        }
    }

    /// <summary>A sign-in by passkey on the sign-in host, the library stood in for: the passkey answered with its counter.</summary>
    internal static async Task<SignInStep<SignedIn>> FinishSignInAsync(SignInDatabase signIn, Guid account, byte[] credential, uint count, byte[]? pass = null)
    {
        var opened = await signIn.OpenSignInAsync(DateTimeOffset.UtcNow.AddMinutes(5), _ => Task.FromResult(new SignInCeremony("{}", "{}")), Cancel);
        return await signIn.FinishSignInAsync(
            opened.Ceremony,
            (_, _) => Task.FromResult<AssertedPasskey?>(new AssertedPasskey(account, credential, count)),
            new PassToMake(pass ?? World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
            Cancel
        );
    }

    /// <summary>
    /// The owner signed in part of the way: the account's pass, the team's pass from it, and a
    /// code from that, none of them used yet.
    /// </summary>
    internal static async Task<(byte[] Pass, byte[] TeamPass, byte[] Code, byte[] Challenge)> PartWayAsync(TestCluster cluster, TeamOf team, uint count)
    {
        var (pass, teamPass, code, challenge) = (World.MadeUp(), World.MadeUp(), World.MadeUp(), World.MadeUp());
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var signIn = new SignInDatabase(database);
        Assert.IsType<SignInStep<SignedIn>.Done>(await FinishSignInAsync(signIn, team.User, team.Credential, count, pass));
        Assert.IsType<SignInStep<PassOfTeam>.Done>(await signIn.PickTeamAsync(pass, team.Team, teamPass, Cancel));
        Assert.IsType<SignInStep<PassOfTeam>.Done>(
            await signIn.MakeCodeAsync(teamPass, new CodeToMake(code, challenge, DateTimeOffset.UtcNow.AddSeconds(60)), Cancel)
        );
        return (pass, teamPass, code, challenge);
    }

    /// <summary>A link is used once: a second ceremony opened from it before the first finished is refused, and nothing is written.</summary>
    [Fact]
    public async Task ALinkIsUsedOnce()
    {
        await OneTeam();
        var (link, ceremony) = await OpenedAsync(World.OwnerAddress("alpha"));
        var again = Assert.IsType<RecoveryOpening.Opened>(await World.OpenRecoveryAsync(cluster, link, Cancel)).Ceremony;
        Assert.IsType<SignInStep<Recovered>.Done>(await World.FinishRecoveryAsync(cluster, link, ceremony, RandomNumberGenerator.GetBytes(16), Cancel));
        var state = await State();

        Assert.IsType<SignInStep<Recovered>.Refused>(await World.FinishRecoveryAsync(cluster, link, again, RandomNumberGenerator.GetBytes(16), Cancel));
        Assert.IsType<SignInStep<Recovered>.Refused>(await World.FinishRecoveryAsync(cluster, link, ceremony, RandomNumberGenerator.GetBytes(16), Cancel));

        Assert.Equal(state, await State());
        Assert.False(await Spent(again));
    }

    /// <summary>A link that expired after it was opened is refused before its ceremony is used, and nothing is written.</summary>
    [Fact]
    public async Task ALinkThatExpiredAfterItWasOpenedIsRefused()
    {
        await OneTeam();
        var (link, ceremony) = await OpenedAsync(World.OwnerAddress("alpha"));
        await Hand("update account.recovery set expires_at = now() - interval '1 second'");
        var state = await State();

        Assert.IsType<SignInStep<Recovered>.Refused>(await World.FinishRecoveryAsync(cluster, link, ceremony, RandomNumberGenerator.GetBytes(16), Cancel));

        Assert.Equal(state, await State());
    }

    /// <summary>
    /// A link that ends while the answer is verified (a later link asked, or its time out) is
    /// refused by the one update that uses it: the ceremony's use is committed and nothing else.
    /// </summary>
    [Theory]
    [InlineData("expires_at = now() - interval '1 second'")]
    [InlineData("ended_at = now()")]
    public async Task ALinkThatEndsWhileTheAnswerIsVerifiedIsRefused(string end)
    {
        await OneTeam();
        var (link, ceremony) = await OpenedAsync(World.OwnerAddress("alpha"));
        var kept = await Kept();

        var finished = await World.FinishRecoveryAsync(
            cluster,
            link,
            ceremony,
            RandomNumberGenerator.GetBytes(16),
            Cancel,
            async (state, _) =>
            {
                await Hand($"update account.recovery set {end}");
                return World.NewPasskey(Guid.Parse(state), RandomNumberGenerator.GetBytes(16));
            }
        );

        Assert.Equal(
            "the recovery was used, ended or expired while the answer was verified",
            Assert.IsType<SignInStep<Recovered>.Refused>(finished).Why
        );
        Assert.True(await Spent(ceremony));
        Assert.Equal(kept, await Kept());
    }

    /// <summary>
    /// Another recovery's ceremony is refused, and is used by the refusal: neither account
    /// changes, and each link still finishes with its own ceremony but the one spent.
    /// </summary>
    [Fact]
    public async Task AnotherRecoverysCeremonyIsRefused()
    {
        await OneTeam();
        await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var (alpha, alphaCeremony) = await OpenedAsync(World.OwnerAddress("alpha"));
        var (bravo, bravoCeremony) = await OpenedAsync(World.OwnerAddress("bravo"));
        var kept = await Kept();

        Assert.Equal(
            "the ceremony is another recovery's",
            Assert.IsType<SignInStep<Recovered>.Refused>(await World.FinishRecoveryAsync(cluster, alpha, bravoCeremony, RandomNumberGenerator.GetBytes(16), Cancel)).Why
        );
        Assert.True(await Spent(bravoCeremony));
        Assert.False(await Spent(alphaCeremony));
        Assert.Equal(kept, await Kept());

        Assert.IsType<SignInStep<Recovered>.Refused>(await World.FinishRecoveryAsync(cluster, bravo, bravoCeremony, RandomNumberGenerator.GetBytes(16), Cancel));
        Assert.IsType<SignInStep<Recovered>.Done>(await World.FinishRecoveryAsync(cluster, alpha, alphaCeremony, RandomNumberGenerator.GetBytes(16), Cancel));
    }

    /// <summary>
    /// Each step takes only its own kind of ceremony: an invitation's or a sign-in's is refused by
    /// a recovery, which leaves it unused; a recovery's is refused by enrolling and by signing in,
    /// which leave it unused for its recovery to finish with.
    /// </summary>
    [Fact]
    public async Task EachStepTakesOnlyItsOwnKindOfCeremony()
    {
        var team = await OneTeam();
        var (link, recovery) = await OpenedAsync(World.OwnerAddress("alpha"));
        var (invited, person) = (World.MadeUp(), Guid.CreateVersion7());
        await Hand("insert into team.person (team_id, id, name) values (@team, @person, 'A driver')", ("team", team.Team), ("person", person));
        await Hand(
            """
            insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
            values (@team, uuidv7(), 'driver@example.com', 'driver', @person, (select o.person_id from team.invitation o where o.team_id = @team and o.role = 'owner'), @hash, now() + interval '7 days')
            """,
            ("team", team.Team),
            ("person", person),
            ("hash", invited)
        );
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var signIn = new SignInDatabase(database);
        var key = new InvitationKey(team.Team, invited);
        var registration = Assert.IsType<InvitationOpening.Opened>(
            await signIn.OpenInvitationAsync(
                key,
                DateTimeOffset.UtcNow.AddMinutes(5),
                (registrant, _) => Task.FromResult(new RegistrationCeremony("{}", registrant.Account.ToString("D"))),
                World.NoSignIn,
                Cancel
            )
        ).Ceremony;
        var assertion = (await signIn.OpenSignInAsync(DateTimeOffset.UtcNow.AddMinutes(5), _ => Task.FromResult(new SignInCeremony("{}", "{}")), Cancel)).Ceremony;
        var state = await State();

        foreach (var other in new[] { registration, assertion })
        {
            Assert.IsType<SignInStep<Recovered>.Refused>(await World.FinishRecoveryAsync(cluster, link, other, RandomNumberGenerator.GetBytes(16), Cancel));
            Assert.False(await Spent(other));
        }

        Assert.IsType<InvitationAcceptance.Refused>(
            await signIn.AcceptInvitationAsync(
                key,
                recovery,
                World.Adult,
                World.Today,
                (state, _) => Task.FromResult<VerifiedPasskey?>(World.NewPasskey(Guid.Parse(state), RandomNumberGenerator.GetBytes(16))),
                World.NoAssertion,
                new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
                Cancel
            )
        );
        Assert.IsType<SignInStep<SignedIn>.Refused>(
            await signIn.FinishSignInAsync(
                recovery,
                (_, _) => Task.FromResult<AssertedPasskey?>(new AssertedPasskey(team.User, team.Credential, 5)),
                new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
                Cancel
            )
        );
        Assert.False(await Spent(recovery));
        Assert.Equal(state, await State());

        Assert.IsType<SignInStep<Recovered>.Done>(await World.FinishRecoveryAsync(cluster, link, recovery, RandomNumberGenerator.GetBytes(16), Cancel));
    }

    /// <summary>
    /// An answer the library refuses, and one it takes for another account than the link's, are
    /// refused after the ceremony is used: that use is all that is committed.
    /// </summary>
    [Theory]
    [InlineData("the passkey library refused the answer")]
    [InlineData("the passkey is for another account than the recovery's")]
    public async Task AnAnswerThatIsNotTheAccountsIsRefused(string why)
    {
        await OneTeam();
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var (link, ceremony) = await OpenedAsync(World.OwnerAddress("alpha"));
        var kept = await Kept();

        var finished = await World.FinishRecoveryAsync(
            cluster,
            link,
            ceremony,
            RandomNumberGenerator.GetBytes(16),
            Cancel,
            (_, _) => Task.FromResult(why.Contains("another", StringComparison.Ordinal) ? World.NewPasskey(bravo.User, RandomNumberGenerator.GetBytes(16)) : null)
        );

        Assert.Equal(why, Assert.IsType<SignInStep<Recovered>.Refused>(finished).Why);
        Assert.True(await Spent(ceremony));
        Assert.Equal(kept, await Kept());
    }

    /// <summary>Two finishes of one link at once: one recovers, the other is refused, and the account has one passkey.</summary>
    [Fact]
    public async Task OfTwoFinishesOfOneLinkAtOnceOneRecovers()
    {
        var team = await OneTeam();
        var (link, first) = await OpenedAsync(World.OwnerAddress("alpha"));
        var second = Assert.IsType<RecoveryOpening.Opened>(await World.OpenRecoveryAsync(cluster, link, Cancel)).Ceremony;

        var finished = await Task.WhenAll(
            World.FinishRecoveryAsync(cluster, link, first, RandomNumberGenerator.GetBytes(16), Cancel),
            World.FinishRecoveryAsync(cluster, link, second, RandomNumberGenerator.GetBytes(16), Cancel)
        );

        Assert.Equal(["Done", "Refused"], finished.Select(one => one.GetType().Name).Order(StringComparer.Ordinal));
        Assert.Equal(1L, await Look<long>("select count(*) from account.credential where user_id = @user", ("user", team.User)));
    }

    /// <summary>
    /// What the database refuses in the middle of a recovery (here the new passkey's id, which is
    /// another account's) rolls the whole back: the ceremony and the link unused, the passkeys,
    /// passes and sign-ins as they were.
    /// </summary>
    [Fact]
    public async Task ARefusalOfTheDatabaseRollsTheWholeRecoveryBack()
    {
        await OneTeam();
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var (link, ceremony) = await OpenedAsync(World.OwnerAddress("alpha"));
        var state = await State();

        var failed = await Assert.ThrowsAsync<DatabaseException>(() => World.FinishRecoveryAsync(cluster, link, ceremony, bravo.Credential, Cancel));

        Assert.Contains("credential_credential_id_key", failed.Message, StringComparison.Ordinal);
        Assert.Equal(state, await State());
        Assert.IsType<SignInStep<Recovered>.Done>(await World.FinishRecoveryAsync(cluster, link, ceremony, RandomNumberGenerator.GetBytes(16), Cancel));
    }

    /// <summary>Deleting an account takes its recoveries and the ceremonies bound to them, and no other account's.</summary>
    [Fact]
    public async Task AnAccountDeletedTakesItsRecoveriesAndTheirCeremoniesWithIt()
    {
        var alpha = await OneTeam();
        await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await OpenedAsync(World.OwnerAddress("alpha"));
        await OpenedAsync(World.OwnerAddress("bravo"));

        await World.AsSignInAsync(cluster, connection => connection.RunAsync("delete from account.user_account where id = @user", Cancel, ("user", alpha.User)), Cancel);

        Assert.Equal(
            "recoveries 1, bound ceremonies 1",
            await Look<string>(
                "select format('recoveries %s, bound ceremonies %s', (select count(*) from account.recovery), (select count(*) from account.webauthn_ceremony where recovery_id is not null))"
            )
        );
    }

    /// <summary>Each refused by a rule of the recovery's table or of the ceremony's binding to it, whoever writes it.</summary>
    [Theory]
    [InlineData("update account.recovery set token_hash = sha224('x')", PostgresErrorCodes.CheckViolation, "recovery_token_hash_length")]
    [InlineData("update account.recovery set used_at = now(), ended_at = now()", PostgresErrorCodes.CheckViolation, "recovery_used_or_ended")]
    [InlineData("update account.recovery set user_id = uuidv7()", PostgresErrorCodes.ForeignKeyViolation, "recovery_user_id_fkey")]
    [InlineData(
        "insert into account.recovery (user_id, token_hash, expires_at) select user_id, token_hash, expires_at from account.recovery",
        PostgresErrorCodes.UniqueViolation,
        "recovery_token_hash_key"
    )]
    [InlineData(
        "update account.webauthn_ceremony c set team_id = i.team_id, invitation_id = i.id from team.invitation i where c.recovery_id is not null",
        PostgresErrorCodes.CheckViolation,
        "webauthn_ceremony_one_binding"
    )]
    [InlineData(
        "update account.webauthn_ceremony set recovery_id = uuidv7() where recovery_id is not null",
        PostgresErrorCodes.ForeignKeyViolation,
        "webauthn_ceremony_recovery_fkey"
    )]
    public async Task TheRecoverysOwnRulesHold(string statement, string state, string constraint)
    {
        await OneTeam();
        await OpenedAsync(World.OwnerAddress("alpha"));
        await using var look = cluster.AsSuperuser();

        var refused = await Assert.ThrowsAsync<PostgresException>(() => look.RunAsync(statement, Cancel));

        Assert.Equal((state, constraint), (refused.SqlState, refused.ConstraintName));
    }

    /// <summary>
    /// An address is kept in its lower case (#434, slice 5): the database refuses an account or an
    /// invitation with capitals, so the lower-cased address an ask is given finds the one account
    /// it can name.
    /// </summary>
    [Theory]
    [InlineData("insert into account.user_account (email) values ('Ada@example.com')", "user_account_email_lower")]
    [InlineData("update account.user_account set email = upper(email)", "user_account_email_lower")]
    [InlineData("update team.invitation set email = 'Ada@example.com' where accepted_at is null", "invitation_email_lower")]
    public async Task NoAddressIsKeptWithCapitals(string statement, string constraint)
    {
        await OneTeam();
        await Hand(
            "insert into team.invitation (team_id, role, email, invited_by, token_hash, expires_at) "
                + "select t.team_id, 'viewer', 'ada@example.com', o.person_id, sha256('x'), now() + interval '1 day' "
                + "from team.team t join team.invitation o on o.team_id = t.team_id and o.role = 'owner'"
        );
        await using var look = cluster.AsSuperuser();

        var refused = await Assert.ThrowsAsync<PostgresException>(() => look.RunAsync(statement, Cancel));

        Assert.Equal((PostgresErrorCodes.CheckViolation, constraint), (refused.SqlState, refused.ConstraintName));
    }

    /// <summary>
    /// 0004 over live rows (staging's ceremonies are real): a database at 0003 holding registration
    /// and sign-in ceremonies, used and unused, takes 0004 in a deploy, and they keep working: the
    /// unused ones accept and sign in, the used ones stay refused. 0003 put no check on a
    /// ceremony's kind, so 0004 replaces none.
    /// </summary>
    [Fact]
    public async Task CeremoniesMadeBeforeTheRecoveryTableKeepWorking()
    {
        await cluster.ResetAsync(Cancel);
        await DeployAsync(MigrationFile.Shipped().Take(3).ToArray());
        Assert.Equal(0L, await Look<long>("select count(*) from pg_class where oid::regclass::text = 'account.recovery'"));
        Assert.Equal(
            0L,
            await Look<long>(
                "select count(*) from pg_constraint where conrelid = 'account.webauthn_ceremony'::regclass and contype = 'c' and pg_get_constraintdef(oid) like '%kind%'"
            )
        );

        // This release's statements read 0006's columns of an invitation and write those of an
        // account and a membership, its audit trigger reads those of a membership, and its trigger
        // on the registry reads a team's mark (0010): they are there while the rows of 0003 are
        // written, and taken away before the deploy, which then finds the rows as 0003's release
        // wrote them.
        await Hand(
            """
            alter table account.user_account add column birth_date date, add column country text;
            alter table team.invitation add column invited_by uuid, add column revoked_at timestamptz,
                add column scoped boolean not null default false, add column guardian_consent_at timestamptz;
            alter table team.membership add column guardian_consent_at timestamptz, add column guardian_consent_by uuid;
            alter table operator.team add column deleted_at timestamptz, add column purge_after timestamptz, add column deleted_by uuid;
            """
        );

        // At 0003: two teams' owners invited, one enrolled (a used registration) and one not (an
        // unused one); the enrolled owner signed in once (a used assertion) and one assertion
        // opened and not answered.
        var (alphaInvited, bravoInvited) = (World.MadeUp(), World.MadeUp());
        var credential = RandomNumberGenerator.GetBytes(16);
        InvitationKey alphaKey, bravoKey;
        Guid usedRegistration, unusedRegistration, usedAssertion, unusedAssertion, account;
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            var signIn = new SignInDatabase(database);
            Task<RegistrationCeremony> Begin(Registrant registrant, IPasskeyLookups _) => Task.FromResult(new RegistrationCeremony("{}", registrant.Account.ToString("D")));
            Task<VerifiedPasskey?> Verify(string state, IPasskeyLookups _) => Task.FromResult<VerifiedPasskey?>(World.NewPasskey(Guid.Parse(state), credential));
            var alpha = Assert.IsType<TeamMaking.Made>(
                await signIn.MakeTeamAsync(new NewTeam("alpha", "Owner of alpha", World.OwnerAddress("alpha"), alphaInvited, DateTimeOffset.UtcNow.AddDays(7)), World.Unmailed, Cancel)
            );
            var bravo = Assert.IsType<TeamMaking.Made>(
                await signIn.MakeTeamAsync(new NewTeam("bravo", "Owner of bravo", World.OwnerAddress("bravo"), bravoInvited, DateTimeOffset.UtcNow.AddDays(7)), World.Unmailed, Cancel)
            );
            (alphaKey, bravoKey) = (new InvitationKey(alpha.Team, alphaInvited), new InvitationKey(bravo.Team, bravoInvited));
            usedRegistration = Assert.IsType<InvitationOpening.Opened>(await signIn.OpenInvitationAsync(alphaKey, DateTimeOffset.UtcNow.AddMinutes(5), Begin, World.NoSignIn, Cancel)).Ceremony;
            account = Assert.IsType<InvitationAcceptance.Accepted>(await signIn.AcceptInvitationAsync(alphaKey, usedRegistration, World.Adult, World.Today, Verify, World.NoAssertion, new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)), Cancel)).Account;
            unusedRegistration = Assert.IsType<InvitationOpening.Opened>(await signIn.OpenInvitationAsync(bravoKey, DateTimeOffset.UtcNow.AddMinutes(5), Begin, World.NoSignIn, Cancel)).Ceremony;
            usedAssertion = (await signIn.OpenSignInAsync(DateTimeOffset.UtcNow.AddMinutes(5), _ => Task.FromResult(new SignInCeremony("{}", "{}")), Cancel)).Ceremony;
            Assert.IsType<SignInStep<SignedIn>.Done>(
                await signIn.FinishSignInAsync(
                    usedAssertion,
                    (_, _) => Task.FromResult<AssertedPasskey?>(new AssertedPasskey(account, credential, 1)),
                    new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
                    Cancel
                )
            );
            unusedAssertion = (await signIn.OpenSignInAsync(DateTimeOffset.UtcNow.AddMinutes(5), _ => Task.FromResult(new SignInCeremony("{}", "{}")), Cancel)).Ceremony;
        }

        // The deploy of this release, then each ceremony used as it would have been.
        await Hand(
            """
            alter table account.user_account drop column birth_date, drop column country;
            drop policy if exists system_read on team.invitation;
            drop policy if exists system_clear on team.invitation;
            alter table team.invitation drop column invited_by, drop column revoked_at, drop column scoped, drop column guardian_consent_at;
            alter table team.membership drop column guardian_consent_at, drop column guardian_consent_by;
            alter table operator.team drop column deleted_at, drop column purge_after, drop column deleted_by;
            """
        );
        await DeployAsync(MigrationFile.Shipped());
        Assert.Equal("4 ceremonies, none bound to a recovery", await Look<string>("select format('%s ceremonies, %s', count(*), case when count(recovery_id) = 0 then 'none bound to a recovery' end) from account.webauthn_ceremony"));
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            var signIn = new SignInDatabase(database);
            Task<VerifiedPasskey?> Verify(string state, IPasskeyLookups _) => Task.FromResult<VerifiedPasskey?>(World.NewPasskey(Guid.Parse(state), RandomNumberGenerator.GetBytes(16)));
            Assert.IsType<InvitationAcceptance.Refused>(await signIn.AcceptInvitationAsync(alphaKey, usedRegistration, World.Adult, World.Today, Verify, World.NoAssertion, new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)), Cancel));
            Assert.IsType<InvitationAcceptance.Accepted>(await signIn.AcceptInvitationAsync(bravoKey, unusedRegistration, World.Adult, World.Today, Verify, World.NoAssertion, new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)), Cancel));
            foreach (var (ceremony, step) in new[] { (usedAssertion, "Refused"), (unusedAssertion, "Done") })
            {
                var finished = await signIn.FinishSignInAsync(
                    ceremony,
                    (_, _) => Task.FromResult<AssertedPasskey?>(new AssertedPasskey(account, credential, 2)),
                    new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
                    Cancel
                );
                Assert.Equal(step, finished.GetType().Name);
            }
        }

        // And the account made at 0003 recovers.
        await World.RecoverAsync(cluster, World.OwnerAddress("alpha"), RandomNumberGenerator.GetBytes(16), Cancel);
    }

    /// <summary>A deploy's two steps on the test database: the guard, then these files.</summary>
    private async Task DeployAsync(IReadOnlyList<MigrationFile> files)
    {
        await using (var setup = cluster.As(TestCluster.Logins.Setup))
        {
            Assert.True(await Guard.RunAsync(setup, TestCluster.Logins, TestCluster.Admin, _ => { }, Cancel));
        }

        await using var migrator = cluster.As(TestCluster.Logins.Migrator, TimeSpan.Zero, errorDetail: true);
        await Migrator.RunAsync(migrator, files, TestCluster.Logins, TestCluster.Admin, _ => { }, Cancel);
    }
}
