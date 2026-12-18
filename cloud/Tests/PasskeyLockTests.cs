using System.Security.Cryptography;
using InfernoCloud.Data;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

/// <summary>
/// Several passkeys for one account (#434 B2) against each step that can meet them, with real
/// concurrency, in both orders: a passkey added against the account's recovery and against its
/// deletion, a passkey added against its credential's id saved by another step, two added at
/// nine, a passkey removed against another removed at two, against a sign-in with it or with the
/// passkey kept under way, against a code of the account redeemed, and against the account's
/// recovery. Each is the data layer's own
/// method; the first is stopped inside it, by the passkey library stood in for or by a row the
/// test holds, and the second sent to wait on what the first holds. Then the test lets go, and
/// what the second finds is asserted.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class PasskeyLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>How long a transaction let go may take to end: far beyond the database's wait for a deadlock (a second).</summary>
    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    /// <summary>
    /// Dee, a driver of alpha, the address confirmed, with two passkeys: the first planted (its
    /// counter at 3), the second added by the data layer; and another pass of the account, which a
    /// test can hold.
    /// </summary>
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

    /// <summary>A gate inside a step: the step says it has reached it, and waits there until let go.</summary>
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

    /// <summary>A ceremony to add a passkey begun for Dee, with a fresh pass by the first passkey: the pass and the ceremony.</summary>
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

    /// <summary>A ceremony to add a passkey finished, by the data layer's own method, stopped at the gate while the answer is verified where one is given.</summary>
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

    /// <summary>A passkey of Dee's removed by the data layer's own method, with a fresh pass by the passkey given.</summary>
    private async Task<SignInStep<PasskeyRemoval>> RemoveAsync(byte[] pass, Guid passkey)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).RemovePasskeyAsync(pass, passkey, SignInApi.EventsShown, Cancel);
    }

    /// <summary>The test's hold of Dee's other pass: a removal waits there as it ends the account's passes, the passkey removed already.</summary>
    private Task<RecoveryLockTests.Held> HoldOtherPassAsync(Scene scene) =>
        RecoveryLockTests.Held.BeginAsync(cluster, "select from account.page_pass where id = @id for update", ("id", scene.OtherPass));

    /// <summary>Dee's passkeys, by their ids in hex, in the order of their places.</summary>
    private Task<string> PasskeysAsync(Scene scene) =>
        Look<string>(
            "select coalesce(string_agg(encode(credential_id, 'hex'), ' ' order by place), '') from account.credential where user_id = @user",
            ("user", scene.Dee)
        );

    private static string Hex(params byte[][] credentials) => string.Join(' ', credentials.Select(Convert.ToHexStringLower));

    private static T Done<T>(SignInStep<T> step) => Assert.IsType<SignInStep<T>.Done>(step).Made;

    private static string Refused<T>(SignInStep<T> step) => Assert.IsType<SignInStep<T>.Refused>(step).Why;

    private const string PassGone = "the pass is not an account's pass that is unexpired";

    // --- A passkey added, and the account's recovery ----------------------------------------------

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

    /// <summary>
    /// The add first, stopped while its answer is verified, the account held: the recovery waits
    /// for the account, then replaces every passkey, the one just added among them.
    /// </summary>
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

    /// <summary>
    /// The recovery first, stopped while its answer is verified, the account held: the add waits
    /// for the account, then finds its pass ended by the recovery, and saves nothing. Were the add
    /// not to hold the account, it would save its passkey beside the recovered one.
    /// </summary>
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

    // --- A passkey added, and the account's deletion ----------------------------------------------

    private async Task<SignInStep<AccountDeletion>> DeleteAsync(Scene scene)
    {
        var pass = await World.AccountPassAsync(cluster, scene.Dee, scene.Second, Cancel);
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).DeleteAccountAsync(pass, scene.Address, Cancel);
    }

    private Task<bool> GoneAsync(Scene scene) => Look<bool>("select not exists (select from account.user_account where id = @id)", ("id", scene.Dee));

    /// <summary>
    /// The add first, stopped while its answer is verified, the account held: the deletion waits
    /// for the account, then deletes it, the passkey just added with it.
    /// </summary>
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

    /// <summary>
    /// The deletion first, stopped at the account's memberships with the account held: the add
    /// waits for the account, then finds its pass gone with the account, and is refused. Were the
    /// add not to hold the account, its passkey would wait on the account's row for its key and
    /// fail on a key that is no longer there.
    /// </summary>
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

    // --- Two added at nine -----------------------------------------------------------------------

    /// <summary>
    /// At nine passkeys, two ceremonies begun; the one finished first (the first begun, or the
    /// second) stopped while its answer is verified, the account held: the other waits for the
    /// account, then counts ten and is refused, writing nothing. Were the count not read under the
    /// hold, both would count nine and the second would fail on the place's key.
    /// </summary>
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

    // --- A passkey added, and its credential's id saved by another step ---------------------------

    /// <summary>
    /// The credential's id of the passkey being added saved by another step first, for another
    /// account: committed before the add (the stood-in library does not look, as the real one
    /// does), or saved while the add is under way, its transaction open as the add's insert comes
    /// to it (the add waits for it on the id's key) and committed then. The add is refused, not
    /// failed: its ceremony is spent and nothing else is written. Were the insert not to stand
    /// aside on the id's key, the add would fail whole on it, which the service answers as the
    /// database failing.
    /// </summary>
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

    // --- Two removed at two ----------------------------------------------------------------------

    /// <summary>
    /// At two passkeys, each removed with a fresh pass by the other; the one removed first (the
    /// first passkey, or the second) stopped as it ends the account's passes, the account and its
    /// passkeys held: the other waits for the account, then finds its pass ended, and is refused.
    /// One passkey remains: never none.
    /// </summary>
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

    // --- A passkey removed, and a sign-in with it under way --------------------------------------

    /// <summary>
    /// A sign-in with the first passkey first, which has moved its counter and is stopped before
    /// it writes the event of its use (the test holds the events' table against writes): the
    /// removal of that passkey holds the account (which the sign-in's key share passes) and waits
    /// for the passkey. Once the sign-in commits, the removal removes the passkey and the sign-in's
    /// pass with every other. Were the passes ended before the passkeys are held, the sign-in's
    /// pass would outlive its passkey.
    /// </summary>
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

    /// <summary>
    /// The removal first, stopped as it ends the account's passes with the passkey removed and the
    /// account held: the sign-in with that passkey waits for it, then finds it gone, is refused,
    /// and makes no pass.
    /// </summary>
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

    // --- A passkey removed, and a sign-in with the passkey kept under way -------------------------

    /// <summary>
    /// A sign-in with the second passkey, the one kept, first, which has moved its counter and is
    /// stopped before it writes the event of its use: the removal of the first passkey holds the
    /// account and waits for the second, which the sign-in holds. Once the sign-in commits, the
    /// removal ends its pass with every other: no pass made before the removal outlives it. Were
    /// the removal not to hold the passkeys it keeps, it would end the passes while the sign-in's
    /// is yet to be written, and that pass would outlive the removal.
    /// </summary>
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

    /// <summary>
    /// The removal of the first passkey first, stopped as it ends the account's passes with the
    /// account and its passkeys held: the sign-in with the second passkey, the one kept, waits for
    /// it as it moves the second's counter, and signs in once the removal commits, its pass made
    /// after the removal and kept. Were the removal not to hold the passkeys it keeps, the sign-in
    /// would make its pass while the removal is under way, and that pass would outlive it.
    /// </summary>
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

    // --- A passkey removed, and a code redeemed --------------------------------------------------

    /// <summary>A code of Dee's for alpha planted, open for a minute: its hash, and the challenge it answers.</summary>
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

    /// <summary>
    /// The removal first, stopped as it ends the account's codes (the test holds another code of
    /// the account), the account held: the code's redeem waits for the account, then finds the
    /// code used, and makes no sign-in.
    /// </summary>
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

    /// <summary>
    /// The redeem first, stopped as it makes the sign-in (the test holds the sign-ins' table
    /// against writes), the account shared: the removal waits for the account, then ends the
    /// sign-in the redeem made with every other.
    /// </summary>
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

    // --- A passkey removed, and the account's recovery -------------------------------------------

    /// <summary>
    /// The recovery first, stopped while its answer is verified, the account held: the removal
    /// waits for the account, then finds its pass ended by the recovery, and is refused; the
    /// recovered passkey is the account's one.
    /// </summary>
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

    /// <summary>
    /// The removal first, stopped as it ends the account's passes with the account and its
    /// passkeys held: the recovery waits for the account, then replaces the passkey that remains.
    /// </summary>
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
