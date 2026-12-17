using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using InfernoCloud.Data;
using InfernoCloud.Service;
using InfernoCloud.SignIn;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace InfernoCloud.Tests;

/// <summary>
/// The sign-in service hosted with staging's addresses and the test database, as a revision of it
/// runs behind the sign-in host: its routes, the passkey library and the data layer, end to end.
/// </summary>
internal sealed class SignInSite : IAsyncDisposable
{
    public const string Origin = "https://auth.staging.inferno.racing";

    private readonly WebApplicationFactory<SignInService> factory;
    private readonly MainDatabase database;

    /// <param name="mail">What the service mails a recovery's link through: a <see cref="RecordingMail"/> unless given.</param>
    /// <param name="clock">The service's time, where a test steps it.</param>
    public SignInSite(
        TestCluster cluster,
        Deployment? deployment = null,
        Action<IServiceCollection>? more = null,
        MainDatabase? database = null,
        IMailSender? mail = null,
        TimeProvider? clock = null
    )
    {
        this.database = database ?? cluster.Service(TestCluster.Logins.SignIn);
        Mail = mail ?? new RecordingMail();
        factory = new WebApplicationFactory<SignInService>().WithWebHostBuilder(host =>
            host.ConfigureTestServices(services =>
            {
                services.AddSingleton(deployment ?? Deployment.Staging);
                services.AddSingleton(this.database);
                services.AddSingleton(Mail);
                if (clock is not null)
                {
                    services.AddSingleton(clock);
                }

                services.AddSingleton<ILoggerProvider>(Log);
                more?.Invoke(services);
            })
        );
        Client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
    }

    public HttpClient Client { get; }

    /// <summary>What the service mails through.</summary>
    public IMailSender Mail { get; }

    /// <summary>What the service wrote to its log, a line a message, oldest first.</summary>
    public CapturedLog Log { get; } = new();

    /// <summary>
    /// A way to the service with no network between, for the web server's client of it: what a
    /// test hosts both services in one process with.
    /// </summary>
    public HttpMessageHandler Handler() => factory.Server.CreateHandler();

    /// <summary>Every route of the service as hosted.</summary>
    public IEnumerable<RouteEndpoint> Routes =>
        factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();

    /// <summary>
    /// A POST as the sign-in host's own page sends one, unless told otherwise. Whatever the answer,
    /// it carries no <c>Access-Control-*</c> header: the service allows another origin nothing.
    /// </summary>
    public async Task<Answer> PostAsync(
        string path,
        string body,
        string? origin = Origin,
        string? header = ApiRoutes.WriteHeaderValue,
        string contentType = "application/json",
        string? cookie = null,
        bool sized = true,
        Action<HttpRequestMessage>? dress = null
    )
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = sized ? new ByteArrayContent(bytes) : new UnsizedContent(bytes),
        };
        request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        if (origin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }

        if (header is not null)
        {
            request.Headers.TryAddWithoutValidation(ApiRoutes.WriteHeader, header);
        }

        if (cookie is not null)
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        }

        dress?.Invoke(request);

        using var response = await Client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(
            response.Headers.Concat(response.Content.Headers),
            header => header.Key.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase)
        );
        return new Answer(
            response.StatusCode,
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            response.Headers.CacheControl?.NoStore == true,
            response.Headers.Contains("Set-Cookie"),
            response.Content.Headers.ContentType?.MediaType
        );
    }

    public Task<Answer> OpenAsync(InvitationLink link, string? cookie = null) =>
        PostAsync(SignInApi.OpenPath, OpenBody(link), cookie: cookie);

    /// <summary>
    /// An invitation accepted: a new account's passkey answer goes with what it declares
    /// (<paramref name="declared"/>; <see cref="World.Adult"/> where the test is not about it), an
    /// account's passkey answer with nothing.
    /// </summary>
    public Task<Answer> AcceptAsync(InvitationLink link, Guid ceremony, string credential, Declared? declared = null, string? cookie = null) =>
        PostAsync(SignInApi.AcceptPath, AcceptBody(link, ceremony, credential, declared), cookie: cookie);

    public static string OpenBody(InvitationLink link) =>
        new JsonObject { ["team"] = link.Team.ToString("D"), ["token"] = Base64Url.EncodeToString(link.Token) }.ToJsonString();

    public static string AcceptBody(InvitationLink link, Guid ceremony, string credential, Declared? declared = null)
    {
        var body = new JsonObject
        {
            ["team"] = link.Team.ToString("D"),
            ["token"] = Base64Url.EncodeToString(link.Token),
            ["ceremony"] = ceremony.ToString("D"),
            ["credential"] = JsonNode.Parse(credential),
        };
        if (declared is not null)
        {
            body["birthDate"] = declared.BirthDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            body["country"] = declared.Country;
        }

        return body.ToJsonString();
    }

    public Task<Answer> BeginAsync() => PostAsync(SignInApi.BeginPath, "{}");

    public Task<Answer> FinishAsync(Guid ceremony, string credential) =>
        PostAsync(SignInApi.FinishPath, new JsonObject { ["ceremony"] = ceremony.ToString("D"), ["credential"] = JsonNode.Parse(credential) }.ToJsonString());

    public Task<Answer> TeamAsync(string pass, Guid team) =>
        PostAsync(SignInApi.TeamPath, new JsonObject { ["pass"] = pass, ["team"] = team.ToString("D") }.ToJsonString());

    public Task<Answer> CodeAsync(string pass, string challenge) =>
        PostAsync(SignInApi.CodePath, new JsonObject { ["pass"] = pass, ["challenge"] = challenge }.ToJsonString());

    /// <summary>The token route, as the web app's server calls it: no <c>Origin</c>, no write header.</summary>
    public Task<Answer> TokenAsync(string code, string verifier, string? origin = null, string? header = null) =>
        PostAsync(ApiRoutes.TokenPath, new JsonObject { ["code"] = code, ["verifier"] = verifier }.ToJsonString(), origin: origin, header: header);

    /// <summary>The revocation route, as the web app's server calls it: no <c>Origin</c>, no write header.</summary>
    public Task<Answer> RevokeAsync(string token, string? origin = null, string? header = null) =>
        PostAsync(ApiRoutes.RevokePath, new JsonObject { ["token"] = token }.ToJsonString(), origin: origin, header: header);

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await factory.DisposeAsync();
        await database.DisposeAsync();
    }

    /// <summary>A body sent with no length, as a browser streaming one would.</summary>
    private sealed class UnsizedContent(byte[] bytes) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(bytes).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}

/// <summary>
/// A log that keeps every message the service's own code writes to it (not the framework's), to
/// read why a request was refused.
/// </summary>
internal sealed class CapturedLog : ILoggerProvider
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> lines = new();

    /// <summary>Every message so far, as "level: message".</summary>
    public IReadOnlyList<string> Lines => [.. lines];

    /// <summary>The messages written since <paramref name="mark"/> (a count of <see cref="Lines"/> taken before).</summary>
    public IReadOnlyList<string> Since(int mark) => [.. lines.Skip(mark)];

    public ILogger CreateLogger(string categoryName) =>
        categoryName.StartsWith("InfernoCloud.", StringComparison.Ordinal) ? new Writer(lines) : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    public void Dispose() { }

    private sealed class Writer(System.Collections.Concurrent.ConcurrentQueue<string> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Enqueue($"{logLevel}: {formatter(state, exception)}");
    }
}

/// <summary>An answer of the sign-in service's, as the tests read it.</summary>
internal sealed record Answer(HttpStatusCode Status, string Body, bool NoStore, bool SetsCookie, string? MediaType)
{
    public const string RefusedBody = """{"error":"refused"}""";

    public JsonElement Json => JsonDocument.Parse(Body).RootElement.Clone();

    public Guid Ceremony => Json.GetProperty("ceremony").GetGuid();

    public JsonElement Options => Json.GetProperty("options");
}

/// <summary>
/// Enrolling by invitation (#434 B2, B7; slice 4), end to end through the sign-in service's routes
/// with a software authenticator: what a good enrolment leaves, exactly, and every answer that is
/// refused, each leaving no account.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class EnrolmentTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Address = "ada@example.com";

    /// <summary>A deployed database with one team made, and the owner's link.</summary>
    private async Task<InvitationLink> TeamAsync(string name = "Alpha Racing", string address = Address)
    {
        var token = InvitationLink.NewToken();
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var made = Assert.IsType<TeamMaking.Made>(
            await new SignInDatabase(database).MakeTeamAsync(
                new NewTeam(name, "Ada Owner", address, InvitationLink.HashOf(token), DateTimeOffset.UtcNow.AddDays(7)),
                World.Unmailed,
                Cancel
            )
        );
        return new InvitationLink(made.Team, token);
    }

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

    /// <summary>How many accounts, passkeys, memberships and passes there are: none, after a refusal.</summary>
    private Task<string> Enrolled() =>
        Look<string>(
            """
            select format('accounts %s, passkeys %s, memberships %s, passes %s',
                (select count(*) from account.user_account), (select count(*) from account.credential), (select count(*) from team.membership),
                (select count(*) from account.page_pass))
            """
        );

    private const string NoneEnrolled = "accounts 0, passkeys 0, memberships 0, passes 0";

    private Task<bool> Spent(Guid ceremony) =>
        Look<bool>("select used_at is not null from account.webauthn_ceremony where id = @id", ("id", ceremony));

    [Fact]
    public async Task AGoodEnrolmentLeavesTheAccountItsPasskeyAndItsMembershipAndClosesTheInvitation()
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        await using var site = new SignInSite(cluster);
        var authenticator = new SoftAuthenticator();

        var opened = await site.OpenAsync(link);
        Assert.Equal(HttpStatusCode.OK, opened.Status);
        Assert.Equal("application/json", opened.MediaType);
        var shown = opened.Json;
        Assert.Equal(
            ("Alpha Racing", "owner", Address, "Ada Owner"),
            (
                shown.GetProperty("teamName").GetString(),
                shown.GetProperty("role").GetString(),
                shown.GetProperty("address").GetString(),
                shown.GetProperty("personName").GetString()
            )
        );

        // The options: staging's relying party, the new account's id as the user handle, the user
        // verified, a discoverable credential, no attestation, five minutes.
        var options = opened.Options;
        Assert.Equal("auth.staging.inferno.racing", options.GetProperty("rp").GetProperty("id").GetString());
        var account = SoftAuthenticator.UserHandleOf(options);
        Assert.Equal(Address, options.GetProperty("user").GetProperty("name").GetString());
        Assert.Equal("Ada Owner", options.GetProperty("user").GetProperty("displayName").GetString());
        var selection = options.GetProperty("authenticatorSelection");
        Assert.Equal(
            ("required", "required", true),
            (
                selection.GetProperty("userVerification").GetString(),
                selection.GetProperty("residentKey").GetString(),
                selection.GetProperty("requireResidentKey").GetBoolean()
            )
        );
        Assert.Equal("none", options.GetProperty("attestation").GetString());
        Assert.Equal(300000, options.GetProperty("timeout").GetInt32());
        Assert.Equal(43, options.GetProperty("challenge").GetString()!.Length);

        var accepted = await site.AcceptAsync(link, opened.Ceremony, authenticator.Register(options, SignInSite.Origin), World.Adult);
        Assert.Equal(HttpStatusCode.OK, accepted.Status);
        Assert.Equal(["pass", "team"], accepted.Json.EnumerateObject().Select(property => property.Name));
        Assert.Equal(link.Team, accepted.Json.GetProperty("team").GetGuid());
        var pass = accepted.Json.GetProperty("pass").GetString()!;
        Assert.Equal(32, Base64Url.DecodeFromChars(pass).Length);
        Assert.Equal((true, false, "application/json"), (accepted.NoStore, accepted.SetsCookie, accepted.MediaType));

        // Exactly what it leaves.
        Assert.Equal(
            $"{account} {Address} verified, no name",
            await Look<string>(
                "select format('%s %s %s, %s', id, email, case when email_verified_at is not null then 'verified' end, coalesce(name, 'no name')) from account.user_account"
            )
        );
        var passkey = await Look<Guid>("select id from account.credential");
        Assert.Equal(
            $"{account} place 1, id {Convert.ToHexStringLower(authenticator.CredentialId)}, key {Convert.ToHexStringLower(authenticator.CoseKey)}, count 0, not backup eligible, {{hybrid,internal}}, never used",
            await Look<string>(
                """
                select format('%s place %s, id %s, key %s, count %s, %s, %s, %s', user_id, place, encode(credential_id, 'hex'),
                    encode(public_key, 'hex'), sign_count, case when is_backup_eligible then 'backup eligible' else 'not backup eligible' end,
                    transports, coalesce(last_used_at::text, 'never used'))
                from account.credential
                """
            )
        );
        var (person, invitation) = (
            await Look<Guid>("select id from team.person where team_id = @team", ("team", link.Team)),
            await Look<Guid>("select id from team.invitation where team_id = @team", ("team", link.Team))
        );
        var membership = await Look<Guid>("select id from team.membership");
        Assert.Equal(
            $"{link.Team} person {person} user {account} owner, not scoped, no end",
            await Look<string>(
                """
                select format('%s person %s user %s %s, %s, %s', team_id, person_id, user_id, role,
                    case when scoped then 'scoped' else 'not scoped' end, coalesce(ends_at::text, 'no end'))
                from team.membership
                """
            )
        );
        Assert.Equal(
            $"{invitation} accepted, no address, owner, person {person}",
            await Look<string>(
                """
                select format('%s %s, %s, %s, person %s', id, case when accepted_at is not null then 'accepted' end,
                    coalesce(email, 'no address'), role, person_id)
                from team.invitation
                """
            )
        );
        Assert.Equal(
            $"""
            operator | - | team made | team {link.Team}
            user | {account} | membership made | membership {membership}
            """,
            await Look<string>(
                """
                select string_agg(concat_ws(' | ', actor_kind, coalesce(actor_id::text, '-'), action, target_kind || ' ' || target_id), e'\n' order by at, id)
                from team.audit_outbox where team_id = @team
                """,
                ("team", link.Team)
            )
        );
        Assert.Equal(
            $"{account} enrolled: by invitation {invitation} of team {link.Team}, passkey {passkey}",
            await Look<string>("select format('%s %s: %s', user_id, kind, detail) from account.user_security_event")
        );
        // The account's pass, as finish makes one: the account's, no team, five minutes, kept as
        // the SHA-256 of what the answer holds.
        Assert.Equal(
            $"{account} no team, 5 minutes, the answer's hash",
            await Look<string>(
                """
                select format('%s %s, %s minutes, %s', user_id, coalesce('team ' || team_id, 'no team'),
                    round(extract(epoch from expires_at - created_at) / 60), case when pass_hash = @hash then 'the answer''s hash' end)
                from account.page_pass
                """,
                ("hash", SHA256.HashData(Base64Url.DecodeFromChars(pass)))
            )
        );
        Assert.Equal(
            $"registration, used, team {link.Team}, invitation {invitation}",
            await Look<string>(
                """
                select format('%s, %s, team %s, invitation %s', kind, case when used_at is not null then 'used' end, team_id, invitation_id)
                from account.webauthn_ceremony
                """
            )
        );

        // Used, the link opens nothing more.
        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), ((await site.OpenAsync(link)).Status, (await site.OpenAsync(link)).Body));
    }

    /// <summary>
    /// What a real browser's <c>toJSON()</c> writes, and what the library reads alone, are both
    /// taken: the page sends the first.
    /// </summary>
    [Fact]
    public async Task TheAnswerIsTakenWithOrWithoutWhatABrowserAddsToIt()
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        await using var site = new SignInSite(cluster);

        var opened = await site.OpenAsync(link);
        var bare = new SoftAuthenticator().Register(opened.Options, SignInSite.Origin, browser: false);

        Assert.Equal(HttpStatusCode.OK, (await site.AcceptAsync(link, opened.Ceremony, bare, World.Adult)).Status);
        Assert.Equal("accounts 1, passkeys 1, memberships 1, passes 1", await Enrolled());
    }

    /// <summary>
    /// The transports a browser reports go into the row as they are: none, when a browser cannot
    /// say (the page's own answer without <c>getTransports</c>), or an empty list.
    /// </summary>
    [Theory]
    [InlineData(true, null, "none")]
    [InlineData(false, new string[0], "{}")]
    [InlineData(false, new[] { "usb" }, "{usb}")]
    public async Task TheTransportsAreKeptAsTheBrowserSaysThem(bool none, string[]? transports, string kept)
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        await using var site = new SignInSite(cluster);
        var opened = await site.OpenAsync(link);

        var answer = await site.AcceptAsync(
            link,
            opened.Ceremony,
            new SoftAuthenticator().Register(opened.Options, SignInSite.Origin, browser: false, transports: transports, noTransports: none),
            World.Adult
        );

        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Equal(kept, await Look<string>("select coalesce(transports::text, 'none') from account.credential"));
    }

    /// <summary>
    /// The transports are read as the library reads the answer: a null says none, a name in any
    /// case is the same name, and of a name given twice the last stands. The members are put into
    /// the answer's <c>response</c> in their order, and the body sent holds them so.
    /// </summary>
    [Theory]
    [InlineData("""{"transports":null}""", "none")]
    [InlineData("""{"Transports":["usb"]}""", "{usb}")]
    [InlineData("""{"TRANSPORTS":[]}""", "{}")]
    [InlineData("""{"transports":null,"Transports":["usb"]}""", "{usb}")]
    [InlineData("""{"transports":["usb"],"Transports":null}""", "none")]
    public async Task TheTransportsAreReadAsTheLibraryReadsThem(string members, string kept)
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        await using var site = new SignInSite(cluster);
        var opened = await site.OpenAsync(link);
        var credential = JsonNode.Parse(
            new SoftAuthenticator().Register(opened.Options, SignInSite.Origin, browser: false, noTransports: true)
        )!.AsObject();
        var response = credential["response"]!.AsObject();
        foreach (var (name, value) in JsonNode.Parse(members)!.AsObject())
        {
            response[name] = value?.DeepClone();
        }

        var body = SignInSite.AcceptBody(link, opened.Ceremony, credential.ToJsonString(), World.Adult);
        Assert.Contains(members[1..^1], body, StringComparison.Ordinal);
        var answer = await site.PostAsync(SignInApi.AcceptPath, body);

        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Equal(kept, await Look<string>("select coalesce(transports::text, 'none') from account.credential"));
    }

    /// <summary>
    /// A passkey already an account's, offered for another invitation (one authenticator, two
    /// teams' links): refused by the library from the real row, the ceremony used, no second
    /// account.
    /// </summary>
    [Fact]
    public async Task APasskeyAlreadyAnAccountsIsRefusedForAnotherInvitation()
    {
        await World.DeployAsync(cluster, Cancel);
        var first = await TeamAsync();
        var second = await TeamAsync("Bravo", "bo@example.com");
        await using var site = new SignInSite(cluster);
        var key = new SoftAuthenticator();
        var opened = await site.OpenAsync(first);
        Assert.Equal(HttpStatusCode.OK, (await site.AcceptAsync(first, opened.Ceremony, key.Register(opened.Options, SignInSite.Origin), World.Adult)).Status);

        var again = await site.OpenAsync(second);
        var answer = await site.AcceptAsync(second, again.Ceremony, key.Register(again.Options, SignInSite.Origin), World.Adult);

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
        Assert.True(await Spent(again.Ceremony));
        Assert.Equal("accounts 1, passkeys 1, memberships 1, passes 1", await Enrolled());
    }

    public static readonly TheoryData<string, string> WrongOrigins = new()
    {
        { "a page of another site", "https://evil.example" },
        { "the service's own run.app address", "https://signin-abc123-an.a.run.app" },
        { "the web app's origin", "https://staging.inferno.racing" },
        { "production's sign-in host", "https://auth.inferno.racing" },
        { "the host over plain http", "http://auth.staging.inferno.racing" },
        { "a host under the sign-in host", "https://x.auth.staging.inferno.racing" },
    };

    /// <summary>The origin the browser signed is not the sign-in host's: refused, though the request's own <c>Origin</c> is.</summary>
    [Theory]
    [MemberData(nameof(WrongOrigins))]
    public async Task AnAnswerSignedForAnotherOriginIsRefused(string what, string origin)
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        await using var site = new SignInSite(cluster);
        var opened = await site.OpenAsync(link);

        var answer = await site.AcceptAsync(link, opened.Ceremony, new SoftAuthenticator().Register(opened.Options, origin), World.Adult);

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
        Assert.Equal(NoneEnrolled, await Enrolled());
        Assert.True(await Spent(opened.Ceremony), what);
    }

    public static readonly TheoryData<string, Func<SoftAuthenticator, JsonElement, string>> WrongAnswers = new()
    {
        { "a frame of another origin", (key, options) => key.Register(options, SignInSite.Origin, crossOrigin: true) },
        { "the web app's relying-party ID", (key, options) => key.Register(options, SignInSite.Origin, relyingParty: "staging.inferno.racing") },
        { "production's relying-party ID", (key, options) => key.Register(options, SignInSite.Origin, relyingParty: "auth.inferno.racing") },
        { "the user not verified", (key, options) => key.Register(options, SignInSite.Origin, flags: SoftAuthenticator.Present | SoftAuthenticator.Attested) },
        { "the user not present", (key, options) => key.Register(options, SignInSite.Origin, flags: SoftAuthenticator.Verified | SoftAuthenticator.Attested) },
        { "a challenge never asked", (key, options) => key.Register(options, SignInSite.Origin, challenge: Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32))) },
        { "an empty credential", (_, _) => "{}" },
        { "a credential of the wrong shape", (_, _) => """{"id":5,"rawId":[1],"type":"public-key","response":{"clientDataJSON":"!","attestationObject":"!"}}""" },
    };

    [Theory]
    [MemberData(nameof(WrongAnswers))]
    public async Task AnAnswerTheLibraryRefusesIsRefusedAndUsesItsCeremony(string what, Func<SoftAuthenticator, JsonElement, string> answerWith)
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        await using var site = new SignInSite(cluster);
        var opened = await site.OpenAsync(link);

        var answer = await site.AcceptAsync(link, opened.Ceremony, answerWith(new SoftAuthenticator(), opened.Options), World.Adult);

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
        Assert.Equal(NoneEnrolled, await Enrolled());
        Assert.True(await Spent(opened.Ceremony), what);
        // The invitation is still open: a fresh ceremony enrols.
        var again = await site.OpenAsync(link);
        Assert.Equal(
            HttpStatusCode.OK,
            (await site.AcceptAsync(link, again.Ceremony, new SoftAuthenticator().Register(again.Options, SignInSite.Origin), World.Adult)).Status
        );
    }

    /// <summary>An answer to one ceremony's challenge, handed to another ceremony of the same invitation.</summary>
    [Fact]
    public async Task TheChallengeOfAnotherCeremonyIsRefused()
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        await using var site = new SignInSite(cluster);
        var first = await site.OpenAsync(link);
        var second = await site.OpenAsync(link);

        var answer = await site.AcceptAsync(link, second.Ceremony, new SoftAuthenticator().Register(first.Options, SignInSite.Origin), World.Adult);

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
        Assert.Equal(NoneEnrolled, await Enrolled());
        Assert.True(await Spent(second.Ceremony));
    }

    /// <summary>
    /// A ceremony opened for one invitation, answered with another's link: in the same team (a
    /// second invitation, made by hand) and in another team. The ceremony is used either way.
    /// </summary>
    [Fact]
    public async Task ACeremonyOfAnotherInvitationIsRefused()
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        var otherToken = InvitationLink.NewToken();
        await Hand(
            """
            insert into team.person (team_id, id, name) values (@team, '00000000-0000-7000-8000-000000000001', 'Bo Driver');
            insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
            values (@team, '00000000-0000-7000-8000-000000000002', 'bo@example.com', 'driver', '00000000-0000-7000-8000-000000000001',
                (select o.person_id from team.invitation o where o.team_id = @team and o.role = 'owner'), @hash, now() + interval '1 day')
            """,
            ("team", link.Team),
            ("hash", InvitationLink.HashOf(otherToken))
        );
        var sameTeam = new InvitationLink(link.Team, otherToken);
        var otherTeam = await TeamAsync("Bravo", "cy@example.com");
        await using var site = new SignInSite(cluster);

        foreach (var other in new[] { sameTeam, otherTeam })
        {
            var opened = await site.OpenAsync(other);
            var answer = await site.AcceptAsync(link, opened.Ceremony, new SoftAuthenticator().Register(opened.Options, SignInSite.Origin), World.Adult);

            Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
            Assert.Equal(NoneEnrolled, await Enrolled());
            Assert.True(await Spent(opened.Ceremony));
        }
    }

    [Fact]
    public async Task AnExpiredCeremonyIsRefused()
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        await using var site = new SignInSite(cluster);
        var opened = await site.OpenAsync(link);
        await Hand("update account.webauthn_ceremony set expires_at = now() - interval '1 second'");

        var answer = await site.AcceptAsync(link, opened.Ceremony, new SoftAuthenticator().Register(opened.Options, SignInSite.Origin), World.Adult);

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
        Assert.Equal(NoneEnrolled, await Enrolled());
    }

    /// <summary>A good answer, given again: the ceremony is used, and the second enrols nothing.</summary>
    [Fact]
    public async Task ASpentCeremonyIsRefused()
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        await using var site = new SignInSite(cluster);
        var opened = await site.OpenAsync(link);
        var credential = new SoftAuthenticator().Register(opened.Options, SignInSite.Origin);
        Assert.Equal(HttpStatusCode.OK, (await site.AcceptAsync(link, opened.Ceremony, credential, World.Adult)).Status);

        var again = await site.AcceptAsync(link, opened.Ceremony, credential, World.Adult);

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (again.Status, again.Body));
        Assert.Equal("accounts 1, passkeys 1, memberships 1, passes 1", await Enrolled());
    }

    /// <summary>The same good answer twice at once: one has the ceremony, and there is one account.</summary>
    [Fact]
    public async Task TheSameAnswerTwiceAtOnceMakesOneAccount()
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        await using var site = new SignInSite(cluster);
        var opened = await site.OpenAsync(link);
        var credential = new SoftAuthenticator().Register(opened.Options, SignInSite.Origin);

        var answers = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => site.AcceptAsync(link, opened.Ceremony, credential, World.Adult)));

        Assert.Equal(
            [(HttpStatusCode.OK, true), (HttpStatusCode.BadRequest, false)],
            answers.Select(answer => (answer.Status, answer.Body.StartsWith("""{"pass":""", StringComparison.Ordinal))).OrderBy(answer => answer.Status)
        );
        Assert.Equal(Answer.RefusedBody, Assert.Single(answers, answer => answer.Status == HttpStatusCode.BadRequest).Body);
        Assert.Equal("accounts 1, passkeys 1, memberships 1, passes 1", await Enrolled());
    }

    /// <summary>Two ceremonies of one invitation, both answered: the invitation is accepted once.</summary>
    [Fact]
    public async Task AnInvitationAcceptedIsRefusedToItsOtherCeremonies()
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        await using var site = new SignInSite(cluster);
        var first = await site.OpenAsync(link);
        var second = await site.OpenAsync(link);
        Assert.Equal(
            HttpStatusCode.OK,
            (await site.AcceptAsync(link, first.Ceremony, new SoftAuthenticator().Register(first.Options, SignInSite.Origin), World.Adult)).Status
        );

        var answer = await site.AcceptAsync(link, second.Ceremony, new SoftAuthenticator().Register(second.Options, SignInSite.Origin), World.Adult);

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
        Assert.Equal("accounts 1, passkeys 1, memberships 1, passes 1", await Enrolled());
    }

    /// <summary>
    /// What makes an invitation one that cannot be accepted, done by hand, at the link's opening
    /// and between the opening and the answer. Each time the same refusal and no account.
    /// </summary>
    public static readonly TheoryData<string, string> Unacceptable = new()
    {
        { "expired", "update team.invitation set expires_at = now() - interval '1 second'" },
        { "accepted", "update team.invitation set accepted_at = now(), email = null" },
        { "naming no person", "update team.invitation set person_id = null" },
        { "its person deleted", "delete from team.person" },
        { "its person removed", "update team.person set removed_at = now()" },
        { "its address cleared", "update team.invitation set email = null" },
        { "its team suspended", "update operator.team set status = 'suspended'" },
    };

    /// <summary>
    /// An account that takes the invitation's address between its opening for a new account and
    /// the answer (a change of address cannot, while the invitation is pending; made by hand here):
    /// the registration is refused, the ceremony used, no second account. Opened again, the
    /// invitation asks for that account's passkey.
    /// </summary>
    [Fact]
    public async Task ARegistrationIsRefusedWhereAnAccountHasTakenTheAddressSince()
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        await using var site = new SignInSite(cluster);
        var opened = await site.OpenAsync(link);
        Assert.False(opened.Json.GetProperty("hasAccount").GetBoolean());
        await Hand($"insert into account.user_account (email) values ('{Address}')");

        var answer = await site.AcceptAsync(link, opened.Ceremony, new SoftAuthenticator().Register(opened.Options, SignInSite.Origin), World.Adult);

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
        Assert.Equal("accounts 1, passkeys 0, memberships 0, passes 0", await Enrolled());
        Assert.True(await Spent(opened.Ceremony));
        Assert.True((await site.OpenAsync(link)).Json.GetProperty("hasAccount").GetBoolean());
    }

    [Theory]
    [MemberData(nameof(Unacceptable))]
    public async Task AnInvitationThatCannotBeAcceptedIsRefusedAtItsOpening(string what, string made)
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        await Hand(made);
        await using var site = new SignInSite(cluster);

        var answer = await site.OpenAsync(link);

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
        Assert.Equal(0L, await Look<long>("select count(*) from account.webauthn_ceremony"));
        Assert.True(await Look<long>("select count(*) from account.user_account") == 0, what);
    }

    [Theory]
    [MemberData(nameof(Unacceptable))]
    public async Task AnInvitationThatCannotBeAcceptedIsRefusedAtTheAnswer(string what, string made)
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        await using var site = new SignInSite(cluster);
        var opened = await site.OpenAsync(link);
        await Hand(made);

        var answer = await site.AcceptAsync(link, opened.Ceremony, new SoftAuthenticator().Register(opened.Options, SignInSite.Origin), World.Adult);

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
        Assert.Equal(0L, await Look<long>("select count(*) from account.credential"));
        Assert.Equal(0L, await Look<long>("select count(*) from team.membership"));
        Assert.True(await Look<long>("select count(*) from account.user_account") == 0, what);
        Assert.True(await Spent(opened.Ceremony));
    }

    /// <summary>A link that names no invitation: an unknown token, another team's, or a team that does not exist.</summary>
    [Fact]
    public async Task ALinkThatNamesNoInvitationIsRefused()
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        var other = await TeamAsync("Bravo", "cy@example.com");
        await using var site = new SignInSite(cluster);

        foreach (
            var wrong in new[]
            {
                new InvitationLink(link.Team, InvitationLink.NewToken()),
                new InvitationLink(other.Team, link.Token),
                new InvitationLink(Guid.CreateVersion7(), link.Token),
            }
        )
        {
            var answer = await site.OpenAsync(wrong);
            Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
        }

        Assert.Equal(0L, await Look<long>("select count(*) from account.webauthn_ceremony"));
    }

    /// <summary>
    /// No key ring (#434 B2): the provider every service is given refuses, and an enrolment, end
    /// to end, never asks it (a counting one in its place, which refuses the same way).
    /// </summary>
    [Fact]
    public async Task AnEnrolmentNeverAsksForAKeyRing()
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        var counting = new CountingKeyRing();
        await using var site = new SignInSite(cluster, more: services => services.AddSingleton<IDataProtectionProvider>(counting));

        var opened = await site.OpenAsync(link);
        var answer = await site.AcceptAsync(link, opened.Ceremony, new SoftAuthenticator().Register(opened.Options, SignInSite.Origin), World.Adult);

        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Equal(0, counting.Asked);
    }

    private sealed class CountingKeyRing : IDataProtectionProvider
    {
        public int Asked;

        public IDataProtector CreateProtector(string purpose)
        {
            Interlocked.Increment(ref Asked);
            throw new InvalidOperationException("asked for a key ring");
        }
    }
}
