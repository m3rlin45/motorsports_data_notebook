using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Inferno.Client;
using InfernoCloud.Tests;

namespace InfernoCloud.TestTool;

/// <summary>Why a step failed, in words that hold no address, link or secret.</summary>
public sealed class Failure(string message) : Exception(message);

/// <summary>The sign-in service's pass for the team, the web app's session, and its view of the sign-in service's pages.</summary>
public sealed record Session(string Pass, string Cookie, string Mark, string View);

/// <summary>Where the services are.</summary>
public sealed record Site(string Web, string SignIn)
{
    public const string Bucket = "inferno-racing-staging-raw";

    public static Site Staging { get; } = new("https://staging.inferno.racing", "https://auth.staging.inferno.racing");

    public static Site Local { get; } = new("http://localhost:8080", "http://localhost:8081");
}

/// <summary>A site's services, asked as their own pages ask them.</summary>
public sealed partial class Services(Site site, HttpMessageHandler handler, Func<Task<string>> accessToken, Func<string[], Task> makeLocally, string folder)
{
    private readonly HttpClient http = new(handler);

    public Site Site => site;

    public Hosts Hosts => site == Site.Local ? Hosts.Local : Hosts.Staging;

    public HttpMessageHandler Handler => handler;

    public async Task<TestUser> NewTeamAsync(string name) => (await NewTeamAsync(name, withMember: false)).Owner;

    /// <summary>A test team's owner and, if asked for, its second member, an engineer.</summary>
    public async Task<(TestUser Owner, TestUser? Member)> NewTeamAsync(string name, bool withMember)
    {
        var (team, secret, memberSecret) = (Guid.CreateVersion7(), RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(32));
        var (owner, member) = ($"owner-{team:N}@inferno.invalid", $"member-{team:N}@inferno.invalid");
        string[] test = [name, "Test owner", owner, "--test", $"{team}", HashOf(secret), .. withMember ? [member, HashOf(memberSecret)] : Array.Empty<string>()];
        await (site == Site.Local ? makeLocally(test) : RunMakeTeamAsync(test));

        // The owner first: a team with members needs one owner.
        return (await EnrolAsync(owner, team, secret), withMember ? await EnrolAsync(member, team, memberSecret) : null);
    }

    private static string HashOf(byte[] secret) => Convert.ToHexStringLower(SHA256.HashData(secret));

    private async Task<TestUser> EnrolAsync(string address, Guid team, byte[] secret)
    {
        var token = Base64Url.EncodeToString(secret);
        var opened = await PostAsync(site.SignIn, "/api/invitation/open", new { team, token });
        var (ceremony, passkey) = (opened.GetProperty("ceremony"), new SoftAuthenticator());
        var credential = JsonElement.Parse(passkey.Register(opened.GetProperty("options"), site.SignIn));
        await PostAsync(site.SignIn, "/api/invitation/accept", new { team, token, ceremony, credential, birthDate = "1985-07-21", country = "JP" });
        var user = new TestUser(address, team, passkey.CredentialId, passkey.UserHandle!, passkey.PrivateKey);
        user.Save(folder);
        return user;
    }

    public async Task<string> AccountPassAsync(TestUser user)
    {
        user.Count++;
        user.Save(folder);
        var account = await AssertAccountAsync(new SoftAuthenticator(user), user.Count);
        return account.GetProperty("pass").GetString()!;
    }

    public async Task<JsonElement> AssertAccountAsync(SoftAuthenticator key, uint count, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var begun = await PostAsync(site.SignIn, "/api/sign-in/begin", new { });
        var credential = JsonElement.Parse(key.Assert(begun.GetProperty("options"), site.SignIn, count));
        return await PostAsync(site.SignIn, "/api/sign-in/finish", new { ceremony = begun.GetProperty("ceremony"), credential }, expected: expected);
    }

    public async Task<Session> SignInAsync(TestUser user)
    {
        var account = await AccountPassAsync(user);
        var picked = await PostAsync(site.SignIn, "/api/sign-in/team", new { pass = account, team = user.Team });
        var pass = picked.GetProperty("pass").GetString()!;

        var verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var made = await PostAsync(site.SignIn, "/api/sign-in/code", new { pass, challenge });
        var (created, headers) = await SendAsync(Request(site.Web, "/api/session/create", new { code = made.GetProperty("code"), verifier }));
        return new Session(pass, headers.GetValues("Set-Cookie").Single().Split(';')[0], created.GetProperty("mark").GetString()!, made.GetProperty("view").GetString()!);
    }

    /// <summary>In the person's place, the link page's requests with a fresh key touch, and the text it then shows.</summary>
    public async Task<string> ApproveAsync(TestUser user, string printed, bool readOnly = false)
    {
        var link = LinkAddress().Match(printed);
        var request = new Dictionary<string, object>
        {
            ["pass"] = (await SignInAsync(user)).Pass,
            ["challenge"] = link.Groups[1].Value,
            ["name"] = Uri.UnescapeDataString(link.Groups[2].Value),
            ["readOnly"] = readOnly,
        };
        if (link.Groups[3].Success)
        {
            request["kind"] = link.Groups[3].Value;
        }

        return (await PostAsync(site.SignIn, "/api/cli/link", request)).GetProperty("paste").GetString()!;
    }

    [GeneratedRegex(@"/link#challenge=([^&\s]+)&name=([^&\s]+)(?:&kind=(\S+))?")]
    private static partial Regex LinkAddress();

    /// <summary>The id of the team's one linked program of that name, as the Team page reads it.</summary>
    public async Task<Guid> LinkedIdAsync(Session session, string name)
    {
        var binding = Base64Url.EncodeToString(SHA256.HashData([.. "inferno-view-browser-v1\n"u8, .. Encoding.ASCII.GetBytes(session.Mark)]));
        var read = await PostAsync(site.SignIn, "/api/view/team", new { view = session.View, binding });
        return read.GetProperty("clis").EnumerateArray().Single(each => each.GetProperty("name").GetString() == name).GetProperty("id").GetGuid();
    }

    public async Task<JsonElement> PostAsync(string origin, string path, object body, Session? session = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var request = Request(origin, path, body);
        if (session is not null)
        {
            request.Headers.Add("Cookie", session.Cookie);
            request.Headers.Add("X-Inferno-Session", session.Mark);
        }

        return (await SendAsync(request, expected)).Body;
    }

    private async Task RunMakeTeamAsync(string[] arguments)
    {
        string[] args = ["signin/InfernoCloud.SignIn.dll", "make-team", .. arguments];
        var operation = await AskCloudRunAsync(HttpMethod.Post, "projects/inferno-racing-staging/locations/asia-northeast1/jobs/make-team:run", Json(new { overrides = new { containerOverrides = new[] { new { args } } } }));
        for (var asked = 0; !operation.TryGetProperty("done", out var done) || !done.GetBoolean(); asked++)
        {
            await Task.Delay(asked < 60 ? TimeSpan.FromSeconds(Math.Min(asked, 5)) : throw new Failure("the job make-team did not end in time"));
            operation = await AskCloudRunAsync(HttpMethod.Get, operation.GetProperty("name").GetString()!);
        }

        if (operation.TryGetProperty("error", out _))
        {
            throw new Failure("the job make-team failed, and its log says why");
        }
    }

    private async Task<JsonElement> AskCloudRunAsync(HttpMethod method, string what, HttpContent? body = null)
    {
        var token = await accessToken();
        var request = new HttpRequestMessage(method, $"https://run.googleapis.com/v2/{what}") { Content = body, Headers = { { "Authorization", $"Bearer {token}" } } };
        return (await SendAsync(request)).Body;
    }

    private async Task<(JsonElement Body, HttpResponseHeaders Headers)> SendAsync(HttpRequestMessage request, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var answer = await http.SendAsync(request);
        return answer.StatusCode == expected
            ? (JsonElement.Parse(await answer.Content.ReadAsStringAsync()), answer.Headers)
            : throw new Failure($"{request.RequestUri!.AbsolutePath} answered {(int)answer.StatusCode}, not {(int)expected}");
    }

    private static HttpRequestMessage Request(string origin, string path, object body) =>
        new(HttpMethod.Post, origin + path) { Content = Json(body), Headers = { { "Origin", origin }, { "X-Inferno", "1" } } };

    private static StringContent Json(object body) => new(JsonSerializer.Serialize(body), new MediaTypeHeaderValue("application/json"));
}
