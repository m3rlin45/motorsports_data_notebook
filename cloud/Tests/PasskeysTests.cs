using System.Text.Json;
using InfernoCloud.Data;
using InfernoCloud.Service;
using InfernoCloud.SignIn;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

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

    /// <summary>The lookups, answered as for a new account, each call written down.</summary>
    private sealed class Recorded(Guid? owner = null) : IPasskeyLookups
    {
        public List<string> Calls { get; } = [];

        public Task<bool> AccountExistsAsync(Guid account)
        {
            Calls.Add($"account exists {account}");
            return Task.FromResult(false);
        }

        public Task<Guid?> AccountOfCredentialAsync(byte[] credentialId)
        {
            Calls.Add($"account of credential {Convert.ToHexStringLower(credentialId)}");
            return Task.FromResult(owner);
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
}
