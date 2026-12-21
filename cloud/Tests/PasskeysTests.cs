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

    [Theory]
    [InlineData(true, SoftAuthenticator.BackupEligible, true)]
    [InlineData(false, SoftAuthenticator.BackupEligible, false)]
    [InlineData(true, 0, false)]
    public async Task TheStorePassesBackupEligibilityToTheLibrary(bool eligible, byte backup, bool taken)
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

    private sealed class Failing(Exception failure) : IPasskeyLookups
    {
        public Task<bool> AccountExistsAsync(Guid account) => throw failure;

        public Task<Guid?> AccountOfCredentialAsync(byte[] credentialId) => throw failure;

        public Task<StoredPasskey?> PasskeyOfAsync(Guid account, byte[] credentialId) => throw failure;

        public Task<IReadOnlyList<KeptPasskey>> PasskeysOfAsync(Guid account) => throw failure;
    }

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

    [Fact]
    public async Task ALookupsFailureIsThrownNotTakenForARefusal()
    {
        var failure = new InvalidOperationException("the database failed");

        var (registering, signingIn) = await ThrownOver(() => new Failing(failure));

        Assert.Same(failure, registering);
        Assert.Same(failure, signingIn);
    }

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
