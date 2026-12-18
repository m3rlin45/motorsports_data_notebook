using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using InfernoCloud.Data;
using InfernoCloud.Service;
using InfernoCloud.SignIn;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace InfernoCloud.Tests;

/// <summary>
/// The passkey library as the sign-in service sets it up (#434 B2), with no database: the
/// relying party and the one origin are the deployment's whatever the request says, and what the
/// library asks of the database is exactly the two lookups.
/// </summary>
/// <remarks>
/// These are also the test of the user manager <see cref="Passkeys"/> builds with null for every
/// constructor argument but the store. They call the library's two passkey calls as the service
/// does, through that user manager: if an update of the framework makes the constructor or either
/// call need one of the arguments left null, the options are not made or no passkey comes back,
/// and every test here that expects one fails. A test that expects a refusal, here or in
/// <see cref="EnrolmentTests"/>, is not that test: a refusal does not say why it was made.
/// </remarks>
public sealed class PasskeysTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>
    /// The lookups, each call written down: answered as for a new account, unless told whose a
    /// credential is, that the account exists, and the passkey it holds.
    /// </summary>
    private sealed class Recorded(Guid? owner = null, bool exists = false, StoredPasskey? passkey = null, IReadOnlyList<KeptPasskey>? kept = null)
        : IPasskeyLookups
    {
        public List<string> Calls { get; } = [];

        public Task<bool> AccountExistsAsync(Guid account)
        {
            Calls.Add($"account exists {account}");
            return Task.FromResult(exists);
        }

        public Task<Guid?> AccountOfCredentialAsync(byte[] credentialId)
        {
            Calls.Add($"account of credential {Convert.ToHexStringLower(credentialId)}");
            return Task.FromResult(owner);
        }

        public Task<StoredPasskey?> PasskeyOfAsync(Guid account, byte[] credentialId)
        {
            Calls.Add($"passkey of {account} {Convert.ToHexStringLower(credentialId)}");
            return Task.FromResult(passkey);
        }

        public Task<IReadOnlyList<KeptPasskey>> PasskeysOfAsync(Guid account)
        {
            Calls.Add($"passkeys of {account}");
            return Task.FromResult(kept ?? []);
        }
    }

    /// <summary>A request as it would arrive if Hosting were not in front: another host, another origin.</summary>
    private static DefaultHttpContext Request(string host, string origin)
    {
        var http = new DefaultHttpContext();
        http.Request.Scheme = "https";
        http.Request.Host = new HostString(host);
        http.Request.Headers.Origin = origin;
        return http;
    }

    private static readonly Passkeys Staging = new(Deployment.Staging, NullLogger.Instance);

    private static async Task<(Registrant Registrant, RegistrationCeremony Ceremony, JsonElement Options)> Begin(HttpContext http, IPasskeyLookups lookups)
    {
        var registrant = new Registrant(Guid.CreateVersion7(), "ada@example.com", "Ada Owner");
        var ceremony = await Staging.BeginRegistrationAsync(registrant, lookups, http, Cancel);
        return (registrant, ceremony, JsonDocument.Parse(ceremony.OptionsJson).RootElement.Clone());
    }

    [Fact]
    public async Task TheRelyingPartyIsTheDeploymentsWhateverTheRequestsHost()
    {
        var (_, _, options) = await Begin(Request("signin-abc123-an.a.run.app", "https://signin-abc123-an.a.run.app"), new Recorded());

        Assert.Equal("auth.staging.inferno.racing", options.GetProperty("rp").GetProperty("id").GetString());
    }

    /// <summary>
    /// An answer signed for the origin the request itself came from, when that is not the
    /// sign-in host, is refused: the library's own check would take it (it holds the answer to
    /// the request's origin), ours holds it to the deployment's. The same answer for the sign-in
    /// host is taken, so the refusal is the origin's.
    /// </summary>
    [Theory]
    [InlineData("signin-abc123-an.a.run.app")]
    [InlineData("staging.inferno.racing")]
    [InlineData("evil.example")]
    public async Task AnAnswerForTheRequestsOwnOriginIsRefusedUnlessItIsTheSignInHost(string host)
    {
        var http = Request(host, $"https://{host}");
        var key = new SoftAuthenticator();

        var (_, refused, options) = await Begin(http, new Recorded());
        Assert.Null(await Staging.VerifyRegistrationAsync(refused.State, key.Register(options, $"https://{host}"), new Recorded(), http, Cancel));

        var (registrant, taken, again) = await Begin(http, new Recorded());
        var passkey = await Staging.VerifyRegistrationAsync(taken.State, key.Register(again, SignInSite.Origin), new Recorded(), http, Cancel);
        Assert.Equal(registrant.Account, passkey?.Account);
    }

    /// <summary>
    /// What the handler demands of the store, exactly: at the options, whether the new account
    /// exists (to leave out its passkeys); at the answer, whose the credential is (to refuse one
    /// already registered). Nothing else is asked.
    /// </summary>
    [Fact]
    public async Task TheLibraryAsksTheDatabaseOnlyTheTwoLookups()
    {
        var http = Request("auth.staging.inferno.racing", SignInSite.Origin);
        var key = new SoftAuthenticator();
        var opening = new Recorded();
        var (registrant, ceremony, options) = await Begin(http, opening);
        var answering = new Recorded();

        var passkey = await Staging.VerifyRegistrationAsync(ceremony.State, key.Register(options, SignInSite.Origin), answering, http, Cancel);

        Assert.NotNull(passkey);
        Assert.Equal([$"account exists {registrant.Account}"], opening.Calls);
        Assert.Equal([$"account of credential {Convert.ToHexStringLower(key.CredentialId)}"], answering.Calls);
    }

    /// <summary>A credential that is already an account's is refused by the library.</summary>
    [Fact]
    public async Task ACredentialAlreadyAnAccountsIsRefused()
    {
        var http = Request("auth.staging.inferno.racing", SignInSite.Origin);
        var (_, ceremony, options) = await Begin(http, new Recorded());

        Assert.Null(
            await Staging.VerifyRegistrationAsync(
                ceremony.State,
                new SoftAuthenticator().Register(options, SignInSite.Origin),
                new Recorded(Guid.CreateVersion7()),
                http,
                Cancel
            )
        );
    }

    /// <summary>The passkey as the library read it: what the account's first credential row holds.</summary>
    [Fact]
    public async Task ThePasskeyIsTheAuthenticatorsKeyAndItsFacts()
    {
        var http = Request("auth.staging.inferno.racing", SignInSite.Origin);
        var key = new SoftAuthenticator();
        var (registrant, ceremony, options) = await Begin(http, new Recorded());

        var passkey = await Staging.VerifyRegistrationAsync(ceremony.State, key.Register(options, SignInSite.Origin), new Recorded(), http, Cancel);

        Assert.NotNull(passkey);
        Assert.Equal(
            (registrant.Account, Convert.ToHexString(key.CredentialId), Convert.ToHexString(key.CoseKey), 0u, false, "hybrid,internal"),
            (
                passkey.Account,
                Convert.ToHexString(passkey.CredentialId),
                Convert.ToHexString(passkey.PublicKey),
                passkey.SignCount,
                passkey.IsBackupEligible,
                string.Join(",", passkey.Transports ?? [])
            )
        );
    }

    /// <summary>A passkey saved for a new account, as its row then holds it, and the authenticator that holds it.</summary>
    private static async Task<(Guid Account, StoredPasskey Stored, SoftAuthenticator Key)> Saved(
        HttpContext http,
        bool rs256 = false,
        byte flags = SoftAuthenticator.Present | SoftAuthenticator.Verified | SoftAuthenticator.Attested
    )
    {
        var key = new SoftAuthenticator(rs256);
        var (registrant, ceremony, options) = await Begin(http, new Recorded());
        var passkey = await Staging.VerifyRegistrationAsync(ceremony.State, key.Register(options, SignInSite.Origin, flags: flags), new Recorded(), http, Cancel);
        Assert.NotNull(passkey);
        Assert.Equal(registrant.Account, passkey.Account);
        return (passkey.Account, new StoredPasskey(passkey.PublicKey, passkey.SignCount, passkey.IsBackupEligible, DateTime.UtcNow), key);
    }

    private static async Task<(SignInCeremony Ceremony, JsonElement Options)> BeginSignIn(HttpContext http, IPasskeyLookups lookups)
    {
        var ceremony = await Staging.BeginSignInAsync(lookups, http, Cancel);
        return (ceremony, JsonDocument.Parse(ceremony.OptionsJson).RootElement.Clone());
    }

    private static HttpContext SignInHost => Request("auth.staging.inferno.racing", SignInSite.Origin);

    /// <summary>
    /// What the handler demands of the store at a sign-in, exactly: nothing at the options (no
    /// account is named, so no credential is listed and the state names no user); at the answer,
    /// whether the account the user handle names exists (the handle as registered, the account's
    /// id in its usual form), then that account's passkey by the credential's id. Nothing else is
    /// asked, and the passkey handed back is the account's with the answer's counter.
    /// </summary>
    [Fact]
    public async Task AtASignInTheLibraryAsksForTheAccountAndThenItsPasskeyAndNothingElse()
    {
        var http = SignInHost;
        var (account, stored, key) = await Saved(http);
        var opening = new Recorded();

        var (ceremony, options) = await BeginSignIn(http, opening);

        Assert.Empty(opening.Calls);
        Assert.Equal("auth.staging.inferno.racing", options.GetProperty("rpId").GetString());
        Assert.Equal("required", options.GetProperty("userVerification").GetString());
        Assert.Equal(300000, options.GetProperty("timeout").GetInt32());
        Assert.Equal(43, options.GetProperty("challenge").GetString()!.Length);
        Assert.True(!options.TryGetProperty("allowCredentials", out var allowed) || allowed.GetArrayLength() == 0);
        Assert.DoesNotContain("user", options.EnumerateObject().Select(property => property.Name));
        Assert.DoesNotContain(account.ToString("D"), ceremony.State, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(account.ToString("D"), Encoding.UTF8.GetString(key.UserHandle!));

        var answering = new Recorded(exists: true, passkey: stored);
        var asserted = await Staging.VerifySignInAsync(ceremony.State, key.Assert(options, SignInSite.Origin, count: 7), answering, http, Cancel);

        Assert.Equal(
            (account, Convert.ToHexString(key.CredentialId), 7u),
            (asserted?.Account, Convert.ToHexString(asserted?.CredentialId ?? []), asserted?.SignCount)
        );
        Assert.Equal([$"account exists {account}", $"passkey of {account} {Convert.ToHexStringLower(key.CredentialId)}"], answering.Calls);
    }

    /// <summary>
    /// The counter, as the library holds it: when the stored one or the answered one is not zero,
    /// the answered one must be above the stored one; both at zero (an authenticator that keeps
    /// none) is taken every time.
    /// </summary>
    [Theory]
    [InlineData(0u, 0u, true)]
    [InlineData(0u, 1u, true)]
    [InlineData(5u, 6u, true)]
    [InlineData(5u, 5u, false)]
    [InlineData(5u, 4u, false)]
    [InlineData(5u, 0u, false)]
    public async Task TheLibraryTakesACounterOnlyAboveTheStoredOne(uint stored, uint answered, bool taken)
    {
        var http = SignInHost;
        var (account, passkey, key) = await Saved(http);
        var (ceremony, options) = await BeginSignIn(http, new Recorded());

        var asserted = await Staging.VerifySignInAsync(
            ceremony.State,
            key.Assert(options, SignInSite.Origin, count: answered),
            new Recorded(exists: true, passkey: passkey with { SignCount = stored }),
            http,
            Cancel
        );

        Assert.Equal(taken ? answered : null, asserted?.SignCount);
        Assert.Equal(taken ? account : null, asserted?.Account);
    }

    /// <summary>
    /// The backup flags, as the library holds them: the answer's backup eligibility must be the
    /// stored one, and a passkey not eligible cannot say it is backed up. Whether it is backed up
    /// is not stored and nothing is held to it.
    /// </summary>
    [Theory]
    [InlineData(false, 0, true)]
    [InlineData(true, SoftAuthenticator.BackupEligible, true)]
    [InlineData(true, SoftAuthenticator.BackupEligible | SoftAuthenticator.BackedUp, true)]
    [InlineData(false, SoftAuthenticator.BackupEligible, false)]
    [InlineData(true, 0, false)]
    [InlineData(false, SoftAuthenticator.BackedUp, false)]
    public async Task TheLibraryHoldsTheAnswersBackupEligibilityToTheStoredOne(bool eligible, byte backup, bool taken)
    {
        var http = SignInHost;
        var (_, passkey, key) = await Saved(http);
        var (ceremony, options) = await BeginSignIn(http, new Recorded());

        var asserted = await Staging.VerifySignInAsync(
            ceremony.State,
            key.Assert(options, SignInSite.Origin, flags: (byte)(SoftAuthenticator.Present | SoftAuthenticator.Verified | backup)),
            new Recorded(exists: true, passkey: passkey with { IsBackupEligible = eligible }),
            http,
            Cancel
        );

        Assert.Equal(taken, asserted is not null);
    }

    public static readonly TheoryData<string, Func<SoftAuthenticator, JsonElement, string>> WrongAssertions = new()
    {
        { "the user not verified", (key, options) => key.Assert(options, SignInSite.Origin, flags: SoftAuthenticator.Present) },
        { "the user not present", (key, options) => key.Assert(options, SignInSite.Origin, flags: SoftAuthenticator.Verified) },
        { "another origin", (key, options) => key.Assert(options, "https://staging.inferno.racing") },
        { "a frame of another origin", (key, options) => key.Assert(options, SignInSite.Origin, crossOrigin: true) },
        { "the web app's relying-party ID", (key, options) => key.Assert(options, SignInSite.Origin, relyingParty: "staging.inferno.racing") },
        { "a challenge never asked", (key, options) => key.Assert(options, SignInSite.Origin, challenge: Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32))) },
        { "signed by another key", (key, options) => key.Assert(options, SignInSite.Origin, signedBy: new SoftAuthenticator()) },
        { "no user handle", (key, options) => key.Assert(options, SignInSite.Origin, noUserHandle: true) },
    };

    /// <summary>Each answer the library is to refuse, refused with the stored passkey it would otherwise take.</summary>
    [Theory]
    [MemberData(nameof(WrongAssertions))]
    public async Task AnAssertionTheLibraryRefusesIsRefused(string what, Func<SoftAuthenticator, JsonElement, string> answerWith)
    {
        var http = SignInHost;
        var (_, passkey, key) = await Saved(http);
        var (ceremony, options) = await BeginSignIn(http, new Recorded());

        Assert.NotNull(await Staging.VerifySignInAsync(ceremony.State, key.Assert(options, SignInSite.Origin), new Recorded(exists: true, passkey: passkey), http, Cancel));
        Assert.True(
            await Staging.VerifySignInAsync(ceremony.State, answerWith(key, options), new Recorded(exists: true, passkey: passkey), http, Cancel) is null,
            what
        );
    }

    /// <summary>A user handle of no account, and an account that has no such passkey, are refused.</summary>
    [Fact]
    public async Task APasskeyTheAccountDoesNotHoldIsRefused()
    {
        var http = SignInHost;
        var (_, passkey, key) = await Saved(http);
        var (ceremony, options) = await BeginSignIn(http, new Recorded());
        var answer = key.Assert(options, SignInSite.Origin);

        Assert.Null(await Staging.VerifySignInAsync(ceremony.State, answer, new Recorded(exists: false, passkey: passkey), http, Cancel));
        var none = new Recorded(exists: true);
        Assert.Null(await Staging.VerifySignInAsync(ceremony.State, answer, none, http, Cancel));
        Assert.Equal(2, none.Calls.Count);
    }

    /// <summary>
    /// An RS256 key (what Windows Hello commonly makes) is saved and signs in, as an ES256 one
    /// does: the library allows every algorithm it supports, RS256 among them.
    /// </summary>
    [Fact]
    public async Task AnRs256PasskeyIsSavedAndSignsIn()
    {
        var http = SignInHost;
        var (account, passkey, key) = await Saved(http, rs256: true);
        Assert.Equal(-257, key.Algorithm);
        Assert.Equal(Convert.ToHexString(key.CoseKey), Convert.ToHexString(passkey.PublicKey));
        var (ceremony, options) = await BeginSignIn(http, new Recorded());

        var asserted = await Staging.VerifySignInAsync(ceremony.State, key.Assert(options, SignInSite.Origin), new Recorded(exists: true, passkey: passkey), http, Cancel);

        Assert.Equal(account, asserted?.Account);
    }

    /// <summary>The lookups failing as the database fails, or as a cancelled request does: every call throws <paramref name="failure"/>.</summary>
    private sealed class Failing(Exception failure) : IPasskeyLookups
    {
        public Task<bool> AccountExistsAsync(Guid account) => throw failure;

        public Task<Guid?> AccountOfCredentialAsync(byte[] credentialId) => throw failure;

        public Task<StoredPasskey?> PasskeyOfAsync(Guid account, byte[] credentialId) => throw failure;

        public Task<IReadOnlyList<KeptPasskey>> PasskeysOfAsync(Guid account) => throw failure;
    }

    /// <summary>
    /// An answer to a registration and one to a sign-in, each verified over <paramref name="lookups"/>:
    /// what each call threw (null where it threw nothing).
    /// </summary>
    private static async Task<(Exception? Registering, Exception? SigningIn)> ThrownOver(Func<IPasskeyLookups> lookups, Func<Guid, StoredPasskey, IPasskeyLookups>? signingIn = null)
    {
        var http = SignInHost;
        var key = new SoftAuthenticator();
        var (_, registration, creation) = await Begin(http, new Recorded());
        var answer = key.Register(creation, SignInSite.Origin);
        var registering = await Record.ExceptionAsync(() => Staging.VerifyRegistrationAsync(registration.State, answer, lookups(), http, Cancel));

        var (account, stored, saved) = await Saved(http);
        var (assertion, request) = await BeginSignIn(http, new Recorded());
        var signingInLookups = signingIn is null ? lookups() : signingIn(account, stored);
        var signing = await Record.ExceptionAsync(() =>
            Staging.VerifySignInAsync(assertion.State, saved.Assert(request, SignInSite.Origin), signingInLookups, http, Cancel)
        );
        return (registering, signing);
    }

    /// <summary>
    /// The library turns any exception inside an answer's verification but a cancellation into a
    /// refusal; a lookup's failure is thrown again to the caller instead, so that the database's
    /// failure is the request's (503, rolled back), not a passkey refused (400).
    /// </summary>
    [Fact]
    public async Task ALookupsFailureIsThrownNotTakenForARefusal()
    {
        var failure = new InvalidOperationException("the database failed");

        var (registering, signingIn) = await ThrownOver(() => new Failing(failure));

        Assert.Same(failure, registering);
        Assert.Same(failure, signingIn);
    }

    /// <summary>
    /// A fault of the store's own, not a lookup's, is thrown again too: here a row whose counter
    /// cannot be one (the store hands the library a counter it holds to 32 bits).
    /// </summary>
    [Fact]
    public async Task AStoresOwnFaultIsThrownNotTakenForARefusal()
    {
        var (registering, signingIn) = await ThrownOver(
            () => new Recorded(),
            (_, stored) => new Recorded(exists: true, passkey: stored with { SignCount = -1 })
        );

        Assert.Null(registering);
        Assert.IsType<OverflowException>(signingIn);
    }

    /// <summary>A cancellation still cancels: the library lets it through, and it is not taken for a refusal or a fault.</summary>
    [Fact]
    public async Task ACancellationStillCancels()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var cancellation = new OperationCanceledException(cancelled.Token);

        var (registering, signingIn) = await ThrownOver(() => new Failing(cancellation));

        Assert.Same(cancellation, registering);
        Assert.Same(cancellation, signingIn);
    }

    /// <summary>
    /// A user manager that, at the library's first question (whether the account the user handle
    /// names exists), also asks the store for the account's name, which neither ceremony needs: a
    /// later library's call to a member the store refuses, planted.
    /// </summary>
    private sealed class AskingTheName(IUserStore<PasskeyAccount> store)
        : UserManager<PasskeyAccount>(store, null!, null!, null!, null!, null!, null!, null!, null!)
    {
        public override async Task<PasskeyAccount?> FindByIdAsync(string userId)
        {
            var account = await base.FindByIdAsync(userId);
            if (account is not null)
            {
                await GetUserNameAsync(account);
            }

            return account;
        }
    }

    /// <summary>
    /// A call of the library's to a member the store refuses is not taken for a refusal of the
    /// answer: the library turns the store's exception into a failed result, and the ceremony's
    /// faults kept it, to be thrown again as they throw a lookup's failure.
    /// </summary>
    [Fact]
    public async Task ACallToAMemberTheStoreRefusesIsKeptToBeThrown()
    {
        var http = SignInHost;
        var (_, stored, key) = await Saved(http);
        var (ceremony, options) = await BeginSignIn(http, new Recorded());
        var faults = new Faults();
        using var users = new AskingTheName(new LookupStore(new Recorded(exists: true, passkey: stored), faults));

        var result = await new PasskeyHandler<PasskeyAccount>(
            users,
            Options.Create(new IdentityPasskeyOptions { ServerDomain = Deployment.Staging.RelyingPartyId })
        ).PerformAssertionAsync(
            new PasskeyAssertionContext
            {
                HttpContext = http,
                CredentialJson = key.Assert(options, SignInSite.Origin),
                AssertionState = ceremony.State,
            }
        );

        Assert.False(result.Succeeded);
        var swallowed = Assert.IsType<NotSupportedException>(result.Failure.InnerException);
        Assert.Same(swallowed, Assert.Throws<NotSupportedException>(faults.ThrowIfAny));
        Assert.Equal("The passkey library asked the store for GetUserNameAsync, which neither enrolment, a recovery, a passkey added nor sign-in answers.", swallowed.Message);
    }
}
