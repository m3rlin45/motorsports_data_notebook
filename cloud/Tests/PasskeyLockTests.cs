using System.Security.Cryptography;
using InfernoCloud.Data;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class PasskeyLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    private sealed record Scene(Guid Team, Guid Dee, string Address, byte[] First, Guid FirstId, byte[] Second, Guid SecondId, Guid OtherPass);

    private async Task<Scene> SceneAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var (_, dee) = await World.AddMemberAsync(cluster, alpha, "Dee Driver", "driver", Cancel);
        var (first, second, other) = (RandomNumberGenerator.GetBytes(16), RandomNumberGenerator.GetBytes(16), Guid.CreateVersion7());
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                """
                update account.user_account set email_verified_at = now() where id = @user;
                insert into account.credential (user_id, place, credential_id, public_key, sign_count, is_backup_eligible, transports)
                values (@user, 1, @credential, @key, 3, true, '{internal}');
                """,
                Cancel,
                ("user", dee),
                ("credential", first),
                ("key", RandomNumberGenerator.GetBytes(77))
            );
        }

        var added = Assert.IsType<SignInStep<PasskeyAdded>.Done>(await World.AddPasskeyAsync(cluster, dee, first, second, Cancel)).Made;
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                "insert into account.page_pass (id, user_id, pass_hash, expires_at) values (@other, @user, @hash, now() + interval '5 minutes')",
                Cancel,
                ("other", other),
                ("user", dee),
                ("hash", World.MadeUp())
            );
        }

        return new Scene(
            alpha.Team,
            dee,
            await Look<string>("select email from account.user_account where id = @id", ("id", dee)),
            first,
            await Look<Guid>("select id from account.credential where credential_id = @id", ("id", first)),
            second,
            added.Passkey,
            other
        );
    }

    private sealed class Gate
    {
        private readonly TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource go = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task PassAsync()
        {
            reached.SetResult();
            await go.Task;
        }

        public Task ReachedAsync() => reached.Task.WaitAsync(Ends, Cancel);

        public void Open() => go.SetResult();
    }

    private async Task<(byte[] Pass, Guid Ceremony)> BegunAsync(Scene scene)
    {
        var pass = await World.AccountPassAsync(cluster, scene.Dee, scene.First, Cancel);
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var opened = Assert.IsType<SignInStep<NewPasskeyOpening>.Done>(
            await new SignInDatabase(database).BeginNewPasskeyAsync(
                pass,
                scene.Address,
                DateTimeOffset.UtcNow.AddMinutes(5),
                (registrant, _) => Task.FromResult(new RegistrationCeremony("{}", registrant.Account.ToString("D"))),
                Cancel
            )
        );
        return (pass, opened.Made.Ceremony);
    }

    private async Task<SignInStep<PasskeyAdded>> FinishAddAsync((byte[] Pass, Guid Ceremony) begun, byte[] credential, Gate? gate = null)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).AddPasskeyAsync(
            begun.Pass,
            begun.Ceremony,
            null,
            async (state, _) =>
            {
                if (gate is not null)
                {
                    await gate.PassAsync();
                }

                return World.NewPasskey(Guid.Parse(state), credential);
            },
            Cancel
        );
    }

    private async Task<SignInStep<PasskeyRemoval>> RemoveAsync(byte[] pass, Guid passkey)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).RemovePasskeyAsync(pass, passkey, SignInApi.EventsShown, Cancel);
    }

    private Task<RecoveryLockTests.Held> HoldOtherPassAsync(Scene scene) =>
        RecoveryLockTests.Held.BeginAsync(cluster, "select from account.page_pass where id = @id for update", ("id", scene.OtherPass));

    private Task<string> PasskeysAsync(Scene scene) =>
        Look<string>(
            "select coalesce(string_agg(encode(credential_id, 'hex'), ' ' order by place), '') from account.credential where user_id = @user",
            ("user", scene.Dee)
        );

    private static string Hex(params byte[][] credentials) => string.Join(' ', credentials.Select(Convert.ToHexStringLower));

    private static T Done<T>(SignInStep<T> step) => Assert.IsType<SignInStep<T>.Done>(step).Made;

    private static string Refused<T>(SignInStep<T> step) => Assert.IsType<SignInStep<T>.Refused>(step).Why;

    private const string PassGone = "the pass is not an account's pass that is unexpired";

    private async Task<(byte[] Link, Guid Ceremony)> RecoveryAsync(Scene scene)
    {
        var (asking, link) = await World.AskRecoveryAsync(cluster, scene.Address, Cancel);
        Assert.IsType<RecoveryAsking.Made>(asking);
        return (link, Assert.IsType<RecoveryOpening.Opened>(await World.OpenRecoveryAsync(cluster, link, Cancel)).Ceremony);
    }

    private Task<SignInStep<Recovered>> FinishRecoveryAsync((byte[] Link, Guid Ceremony) recovery, byte[] credential, Gate? gate = null) =>
        World.FinishRecoveryAsync(
            cluster,
            recovery.Link,
            recovery.Ceremony,
            credential,
            Cancel,
            async (state, _) =>
            {
                if (gate is not null)
                {
                    await gate.PassAsync();
                }

                return World.NewPasskey(Guid.Parse(state), credential);
            }
        );

    [Fact]
    public async Task AnAddFirstIsReplacedByTheRecovery()
    {
        var scene = await SceneAsync();
        var begun = await BegunAsync(scene);
        var recovery = await RecoveryAsync(scene);
        var (third, recovered, gate) = (RandomNumberGenerator.GetBytes(16), RandomNumberGenerator.GetBytes(16), new Gate());
        var adding = FinishAddAsync(begun, third, gate);
        await gate.ReachedAsync();
        var recovering = FinishRecoveryAsync(recovery, recovered);
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(recovering.IsCompleted);

        gate.Open();

        Assert.Equal(3, Done(await adding.WaitAsync(Ends, Cancel)).Place);
        Done(await recovering.WaitAsync(Ends, Cancel));
        Assert.Equal(Hex(recovered), await PasskeysAsync(scene));
    }

    [Fact]
    public async Task ARecoveryFirstRefusesTheAdd()
    {
        var scene = await SceneAsync();
        var begun = await BegunAsync(scene);
        var recovery = await RecoveryAsync(scene);
        var (third, recovered, gate) = (RandomNumberGenerator.GetBytes(16), RandomNumberGenerator.GetBytes(16), new Gate());
        var recovering = FinishRecoveryAsync(recovery, recovered, gate);
        await gate.ReachedAsync();
        var adding = FinishAddAsync(begun, third);
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(adding.IsCompleted);

        gate.Open();

        Done(await recovering.WaitAsync(Ends, Cancel));
        Assert.Equal(PassGone, Refused(await adding.WaitAsync(Ends, Cancel)));
        Assert.Equal(Hex(recovered), await PasskeysAsync(scene));
    }

    private async Task<SignInStep<AccountDeletion>> DeleteAsync(Scene scene)
    {
        var pass = await World.AccountPassAsync(cluster, scene.Dee, scene.Second, Cancel);
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).DeleteAccountAsync(pass, scene.Address, Cancel);
    }

    private Task<bool> GoneAsync(Scene scene) => Look<bool>("select not exists (select from account.user_account where id = @id)", ("id", scene.Dee));

    [Fact]
    public async Task AnAddFirstIsDeletedWithTheAccount()
    {
        var scene = await SceneAsync();
        var begun = await BegunAsync(scene);
        var gate = new Gate();
        var adding = FinishAddAsync(begun, RandomNumberGenerator.GetBytes(16), gate);
        await gate.ReachedAsync();
        var deleting = DeleteAsync(scene);
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(deleting.IsCompleted);

        gate.Open();

        Done(await adding.WaitAsync(Ends, Cancel));
        Assert.True(Done(await deleting.WaitAsync(Ends, Cancel)).Deleted);
        Assert.True(await GoneAsync(scene));
        Assert.Equal("", await PasskeysAsync(scene));
    }

    [Fact]
    public async Task ADeletionFirstRefusesTheAdd()
    {
        var scene = await SceneAsync();
        var begun = await BegunAsync(scene);
        Task<SignInStep<AccountDeletion>> deleting;
        Task<SignInStep<PasskeyAdded>> adding;
        await using (await RecoveryLockTests.Held.BeginAsync(cluster, "select from team.membership where user_id = @user for update", ("user", scene.Dee)))
        {
            deleting = DeleteAsync(scene);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            adding = FinishAddAsync(begun, RandomNumberGenerator.GetBytes(16));
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.True(Done(await deleting.WaitAsync(Ends, Cancel)).Deleted);
        Assert.Equal(PassGone, Refused(await adding.WaitAsync(Ends, Cancel)));
        Assert.True(await GoneAsync(scene));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoAddsAtNineMakeTen(bool firstBegunFirst)
    {
        var scene = await SceneAsync();
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                """
                insert into account.credential (user_id, place, credential_id, public_key, sign_count, is_backup_eligible)
                select @user, place, sha256(convert_to(gen_random_uuid()::text, 'UTF8')), sha256(convert_to(gen_random_uuid()::text, 'UTF8')), 0, true
                from generate_series(3, 9) as place
                """,
                Cancel,
                ("user", scene.Dee)
            );
        }

        var (one, two) = (await BegunAsync(scene), await BegunAsync(scene));
        var (early, late) = firstBegunFirst ? (one, two) : (two, one);
        var gate = new Gate();
        var first = FinishAddAsync(early, RandomNumberGenerator.GetBytes(16), gate);
        await gate.ReachedAsync();
        var second = FinishAddAsync(late, RandomNumberGenerator.GetBytes(16));
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(second.IsCompleted);

        gate.Open();

        Assert.Equal(10, Done(await first.WaitAsync(Ends, Cancel)).Place);
        Assert.Equal("the account has ten passkeys", Refused(await second.WaitAsync(Ends, Cancel)));
        Assert.Equal(10L, await Look<long>("select count(*) from account.credential where user_id = @user", ("user", scene.Dee)));
        Assert.True(await Look<bool>("select used_at is null from account.webauthn_ceremony where id = @id", ("id", late.Ceremony)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACredentialIdSavedFirstRefusesTheAdd(bool savedBefore)
    {
        var scene = await SceneAsync();
        var begun = await BegunAsync(scene);
        var third = RandomNumberGenerator.GetBytes(16);
        var owner = await Look<Guid>("select user_id from team.membership where team_id = @team and role = 'owner'", ("team", scene.Team));
        const string Save =
            "insert into account.credential (user_id, place, credential_id, public_key, sign_count, is_backup_eligible) values (@user, 10, @credential, @key, 0, true)";
        Task<SignInStep<PasskeyAdded>> adding;
        await using (var source = cluster.AsSuperuser())
        await using (var connection = await source.OpenConnectionAsync(Cancel))
        {
            await using var saving = await connection.BeginTransactionAsync(Cancel);
            await connection.RunAsync(Save, Cancel, ("user", owner), ("credential", third), ("key", RandomNumberGenerator.GetBytes(77)));
            if (savedBefore)
            {
                await saving.CommitAsync(Cancel);
                adding = FinishAddAsync(begun, third);
            }
            else
            {
                adding = FinishAddAsync(begun, third);
                await RecoveryLockTests.WaitingAsync(cluster, 1);
                Assert.False(adding.IsCompleted);
                await saving.CommitAsync(Cancel);
            }
        }

        Assert.Equal("the passkey's credential id is saved already", Refused(await adding.WaitAsync(Ends, Cancel)));
        Assert.Equal(Hex(scene.First, scene.Second), await PasskeysAsync(scene));
        Assert.Equal(owner, await Look<Guid>("select user_id from account.credential where credential_id = @id", ("id", third)));
        Assert.False(await Look<bool>("select used_at is null from account.webauthn_ceremony where id = @id", ("id", begun.Ceremony)));
        Assert.Equal(1L, await Look<long>("select count(*) from account.user_security_event where user_id = @user and kind = 'passkey added'", ("user", scene.Dee)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoRemovalsAtTwoLeaveOne(bool firstRemovedFirst)
    {
        var scene = await SceneAsync();
        var byFirst = await World.AccountPassAsync(cluster, scene.Dee, scene.First, Cancel);
        var bySecond = await World.AccountPassAsync(cluster, scene.Dee, scene.Second, Cancel);
        var (early, late) = firstRemovedFirst ? ((bySecond, scene.FirstId), (byFirst, scene.SecondId)) : ((byFirst, scene.SecondId), (bySecond, scene.FirstId));
        Task<SignInStep<PasskeyRemoval>> first;
        Task<SignInStep<PasskeyRemoval>> second;
        await using (await HoldOtherPassAsync(scene))
        {
            first = RemoveAsync(early.Item1, early.Item2);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            second = RemoveAsync(late.Item1, late.Item2);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.True(Done(await first.WaitAsync(Ends, Cancel)).Removed);
        Assert.Equal(PassGone, Refused(await second.WaitAsync(Ends, Cancel)));
        Assert.Equal(firstRemovedFirst ? Hex(scene.Second) : Hex(scene.First), await PasskeysAsync(scene));
    }

    [Fact]
    public async Task ASignInUnderWayIsWaitedForAndItsPassEnded()
    {
        var scene = await SceneAsync();
        var bySecond = await World.AccountPassAsync(cluster, scene.Dee, scene.Second, Cancel);
        var signInPass = World.MadeUp();
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        Task<SignInStep<SignedIn>> signingIn;
        Task<SignInStep<PasskeyRemoval>> removing;
        await using (await RecoveryLockTests.Held.BeginAsync(cluster, "lock table account.user_security_event in share mode"))
        {
            signingIn = RecoveryTests.FinishSignInAsync(new SignInDatabase(database), scene.Dee, scene.First, 1000, signInPass);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            removing = RemoveAsync(bySecond, scene.FirstId);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Done(await signingIn.WaitAsync(Ends, Cancel));
        Assert.True(Done(await removing.WaitAsync(Ends, Cancel)).Removed);
        Assert.Equal(0L, await Look<long>("select count(*) from account.page_pass where pass_hash = @hash", ("hash", signInPass)));
        Assert.Equal(Hex(scene.Second), await PasskeysAsync(scene));
    }

    [Fact]
    public async Task ARemovalFirstRefusesTheSignIn()
    {
        var scene = await SceneAsync();
        var bySecond = await World.AccountPassAsync(cluster, scene.Dee, scene.Second, Cancel);
        var signInPass = World.MadeUp();
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        Task<SignInStep<PasskeyRemoval>> removing;
        Task<SignInStep<SignedIn>> signingIn;
        await using (await HoldOtherPassAsync(scene))
        {
            removing = RemoveAsync(bySecond, scene.FirstId);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            signingIn = RecoveryTests.FinishSignInAsync(new SignInDatabase(database), scene.Dee, scene.First, 1000, signInPass);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.True(Done(await removing.WaitAsync(Ends, Cancel)).Removed);
        Assert.Equal("the passkey's counter did not rise above the one stored, or the passkey is gone", Refused(await signingIn.WaitAsync(Ends, Cancel)));
        Assert.Equal(0L, await Look<long>("select count(*) from account.page_pass where pass_hash = @hash", ("hash", signInPass)));
        Assert.Equal(0L, await Look<long>("select count(*) from account.credential where credential_id = @id", ("id", scene.First)));
    }

    [Fact]
    public async Task ASignInWithThePasskeyKeptUnderWayIsWaitedForAndItsPassEnded()
    {
        var scene = await SceneAsync();
        var bySecond = await World.AccountPassAsync(cluster, scene.Dee, scene.Second, Cancel);
        var signInPass = World.MadeUp();
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        Task<SignInStep<SignedIn>> signingIn;
        Task<SignInStep<PasskeyRemoval>> removing;
        await using (await RecoveryLockTests.Held.BeginAsync(cluster, "lock table account.user_security_event in share mode"))
        {
            signingIn = RecoveryTests.FinishSignInAsync(new SignInDatabase(database), scene.Dee, scene.Second, 1000, signInPass);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            removing = RemoveAsync(bySecond, scene.FirstId);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Done(await signingIn.WaitAsync(Ends, Cancel));
        Assert.True(Done(await removing.WaitAsync(Ends, Cancel)).Removed);
        Assert.Equal(0L, await Look<long>("select count(*) from account.page_pass where pass_hash = @hash", ("hash", signInPass)));
        Assert.Equal(Hex(scene.Second), await PasskeysAsync(scene));
    }

    [Fact]
    public async Task ARemovalFirstHasTheSignInWithThePasskeyKeptWait()
    {
        var scene = await SceneAsync();
        var bySecond = await World.AccountPassAsync(cluster, scene.Dee, scene.Second, Cancel);
        var signInPass = World.MadeUp();
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        Task<SignInStep<PasskeyRemoval>> removing;
        Task<SignInStep<SignedIn>> signingIn;
        await using (await HoldOtherPassAsync(scene))
        {
            removing = RemoveAsync(bySecond, scene.FirstId);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            signingIn = RecoveryTests.FinishSignInAsync(new SignInDatabase(database), scene.Dee, scene.Second, 1000, signInPass);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
            Assert.False(signingIn.IsCompleted);
        }

        Assert.True(Done(await removing.WaitAsync(Ends, Cancel)).Removed);
        Done(await signingIn.WaitAsync(Ends, Cancel));
        Assert.Equal(1L, await Look<long>("select count(*) from account.page_pass where pass_hash = @hash", ("hash", signInPass)));
        Assert.Equal(Hex(scene.Second), await PasskeysAsync(scene));
    }

    private async Task<(Guid Id, byte[] Code, byte[] Challenge)> CodeAsync(Scene scene)
    {
        var (id, code, challenge) = (Guid.CreateVersion7(), World.MadeUp(), World.MadeUp());
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(
            "insert into account.auth_code (id, user_id, team_id, client, code_hash, pkce_challenge, expires_at) values (@id, @user, @team, 'web', @code, @challenge, now() + interval '1 minute')",
            Cancel,
            ("id", id),
            ("user", scene.Dee),
            ("team", scene.Team),
            ("code", code),
            ("challenge", challenge)
        );
        return (id, code, challenge);
    }

    private async Task<SignInStep<SignInMade>> RedeemAsync((Guid Id, byte[] Code, byte[] Challenge) code, byte[] session)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).RedeemCodeAsync(code.Code, code.Challenge, new SessionToMake(session, DateTimeOffset.UtcNow.AddDays(90)), Cancel);
    }

    private Task<string> SessionLeftAsync(byte[] session) =>
        Look<string>(
            "select coalesce((select case when revoked_at is null then 'a live sign-in' else 'a revoked sign-in' end from account.sign_in where credential_hash = @hash), 'nothing')",
            ("hash", session)
        );

    [Fact]
    public async Task ARemovalFirstEndsTheCodeARedeemWaitsWith()
    {
        var scene = await SceneAsync();
        var bySecond = await World.AccountPassAsync(cluster, scene.Dee, scene.Second, Cancel);
        var (code, other, session) = (await CodeAsync(scene), await CodeAsync(scene), World.MadeUp());
        Task<SignInStep<PasskeyRemoval>> removing;
        Task<SignInStep<SignInMade>> redeeming;
        await using (await RecoveryLockTests.Held.BeginAsync(cluster, "select from account.auth_code where id = @id for update", ("id", other.Id)))
        {
            removing = RemoveAsync(bySecond, scene.FirstId);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            redeeming = RedeemAsync(code, session);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.Equal(2, Done(await removing.WaitAsync(Ends, Cancel)).CodesEnded);
        Assert.Equal("the code is not open: unknown, used or expired", Refused(await redeeming.WaitAsync(Ends, Cancel)));
        Assert.Equal("nothing", await SessionLeftAsync(session));
    }

    [Fact]
    public async Task ARedeemFirstHasItsSignInEndedByTheRemoval()
    {
        var scene = await SceneAsync();
        var bySecond = await World.AccountPassAsync(cluster, scene.Dee, scene.Second, Cancel);
        var (code, session) = (await CodeAsync(scene), World.MadeUp());
        Task<SignInStep<SignInMade>> redeeming;
        Task<SignInStep<PasskeyRemoval>> removing;
        await using (await RecoveryLockTests.Held.BeginAsync(cluster, "lock table account.sign_in in share mode"))
        {
            redeeming = RedeemAsync(code, session);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            removing = RemoveAsync(bySecond, scene.FirstId);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Done(await redeeming.WaitAsync(Ends, Cancel));
        var removal = Done(await removing.WaitAsync(Ends, Cancel));
        Assert.Equal((true, 0, 1), (removal.Removed, removal.CodesEnded, removal.SignInsEnded));
        Assert.Equal("a revoked sign-in", await SessionLeftAsync(session));
    }

    [Fact]
    public async Task ARecoveryFirstRefusesTheRemoval()
    {
        var scene = await SceneAsync();
        var bySecond = await World.AccountPassAsync(cluster, scene.Dee, scene.Second, Cancel);
        var recovery = await RecoveryAsync(scene);
        var (recovered, gate) = (RandomNumberGenerator.GetBytes(16), new Gate());
        var recovering = FinishRecoveryAsync(recovery, recovered, gate);
        await gate.ReachedAsync();
        var removing = RemoveAsync(bySecond, scene.FirstId);
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(removing.IsCompleted);

        gate.Open();

        Done(await recovering.WaitAsync(Ends, Cancel));
        Assert.Equal(PassGone, Refused(await removing.WaitAsync(Ends, Cancel)));
        Assert.Equal(Hex(recovered), await PasskeysAsync(scene));
    }

    [Fact]
    public async Task ARemovalFirstIsFollowedByTheRecovery()
    {
        var scene = await SceneAsync();
        var bySecond = await World.AccountPassAsync(cluster, scene.Dee, scene.Second, Cancel);
        var recovery = await RecoveryAsync(scene);
        var recovered = RandomNumberGenerator.GetBytes(16);
        Task<SignInStep<PasskeyRemoval>> removing;
        Task<SignInStep<Recovered>> recovering;
        await using (await HoldOtherPassAsync(scene))
        {
            removing = RemoveAsync(bySecond, scene.FirstId);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            recovering = FinishRecoveryAsync(recovery, recovered);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.True(Done(await removing.WaitAsync(Ends, Cancel)).Removed);
        Done(await recovering.WaitAsync(Ends, Cancel));
        Assert.Equal(Hex(recovered), await PasskeysAsync(scene));
        Assert.Equal(1L, await Look<long>("select count(*) from account.user_security_event where user_id = @user and kind = 'passkey removed'", ("user", scene.Dee)));
    }
}
