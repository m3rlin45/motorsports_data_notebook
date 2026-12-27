using System.Text.RegularExpressions;
using InfernoCloud.Data;
using InfernoCloud.Server;
using InfernoCloud.Service;
using InfernoCloud.SignIn;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace InfernoCloud.Tests;

/// <summary>
/// Every customer route of the web server and the sign-in host is mapped with its declaration (`Permissions`), and is in
/// one of three lists: it has a command, it is for the browser alone, or it has no command yet (#970). The lists here are
/// written by hand, as the second source. The master tool has no customer routes. The database is named and never reached.
/// </summary>
public sealed partial class CustomerRoutesTests
{
    // The CLI's commands, until there is a CLI to ask (#974).
    private static readonly string[] Commands =
    [
        "/api/session/read",
        "/api/files/list",
        "/api/files/delete",
        "/api/files/restore",
        "/api/files/retry",
        "/api/upload/init",
        "/api/upload/commit",
        "/api/view/team",
        "/api/view/audit",
        "/api/view/devices",
    ];

    // A route is added here by a ruling (#433), not by the pull request that maps it.
    private static readonly Dictionary<string, BrowserOnly> ForTheBrowser = new()
    {
        ["/api/sign-in-host"] = BrowserOnly.SignIn,
        ["/api/session/create"] = BrowserOnly.SignIn,
        ["/api/session/end"] = BrowserOnly.SignIn,
        ["/api/web-app"] = BrowserOnly.SignIn,
        ["/api/sign-in/begin"] = BrowserOnly.SignIn,
        ["/api/sign-in/finish"] = BrowserOnly.SignIn,
        ["/api/sign-in/team"] = BrowserOnly.SignIn,
        ["/api/sign-in/code"] = BrowserOnly.SignIn,
        ["/api/cli/link"] = BrowserOnly.SignIn,
        ["/api/account/passkeys/begin"] = BrowserOnly.SignIn,
        ["/api/account/passkeys/finish"] = BrowserOnly.SignIn,
        ["/api/invitation/open"] = BrowserOnly.MailedLink,
        ["/api/invitation/accept"] = BrowserOnly.MailedLink,
        ["/api/recovery/ask"] = BrowserOnly.MailedLink,
        ["/api/recovery/open"] = BrowserOnly.MailedLink,
        ["/api/recovery/finish"] = BrowserOnly.MailedLink,
        ["/api/account/address/confirm"] = BrowserOnly.MailedLink,
        ["/api/account/read"] = BrowserOnly.OwnAccount,
        ["/api/account/events"] = BrowserOnly.OwnAccount,
        ["/api/account/address/ask"] = BrowserOnly.OwnAccount,
        ["/api/account/delete"] = BrowserOnly.OwnAccount,
        ["/api/account/passkeys/rename"] = BrowserOnly.OwnAccount,
        ["/api/account/passkeys/remove"] = BrowserOnly.OwnAccount,
        ["/api/view/account"] = BrowserOnly.OwnAccount,
        ["/api/view/events"] = BrowserOnly.OwnAccount,
        ["/api/account/teams-deleting"] = BrowserOnly.OwnAccount,
        ["/api/files/purge"] = BrowserOnly.PermanentDeletion,
    };

    // By the issue that will give the route its command.
    private static readonly Dictionary<string, int> NoCommandYet = new()
    {
        ["/api/members/read"] = 973,
        ["/api/members/audit"] = 973,
        ["/api/members/invitation/revoke"] = 973,
        ["/api/members/remove"] = 973,
        ["/api/members/role"] = 973,
        ["/api/members/invite"] = 973,
        ["/api/members/hand-over"] = 973,
        ["/api/members/support/grant"] = 973,
        ["/api/members/device/approve"] = 973,
        ["/api/members/device/revoke"] = 973,
        ["/api/cli/end"] = 973,
        ["/api/account/restore-team"] = 973,
        ["/api/account/purge-team-now"] = 973,
        ["/api/race/read"] = 974,
        ["/api/race/write"] = 974,
        ["/api/race/push-key"] = 969,
    };

    // The older uploader's own route is in none of the three: nobody else calls it (#969).
    private const string TheUploaders = "/api/upload/device";

    // Who may ask, where it is not any member, and whether it changes something, which refuses a read-only client.
    private static readonly Dictionary<string, string> Rules = new()
    {
        ["/api/upload/init"] = "Owner, Admin, Engineer, Driver; unscoped; changes",
        ["/api/upload/commit"] = "Owner, Admin, Engineer, Driver; unscoped; changes",
        ["/api/files/list"] = "Any; unscoped",
        ["/api/files/delete"] = "Owner, Admin, Engineer; unscoped; changes",
        ["/api/files/restore"] = "Owner, Admin, Engineer; unscoped; changes",
        ["/api/files/retry"] = "Owner, Admin, Engineer; unscoped; changes",
        ["/api/files/purge"] = "Owner, Admin; unscoped",
        ["/api/race/write"] = "Any; changes",
        ["/api/view/team"] = "Owner, Admin, Engineer",
        ["/api/view/audit"] = "Owner, Admin",
        ["/api/view/devices"] = "Owner, Admin, Engineer; unscoped",
        ["/api/members/read"] = "Owner, Admin, Engineer",
        ["/api/members/audit"] = "Owner, Admin",
        ["/api/members/invitation/revoke"] = "Owner, Admin, Engineer; changes",
        ["/api/members/remove"] = "Owner, Admin; changes",
        ["/api/members/role"] = "Owner, Admin; changes",
        ["/api/members/invite"] = "Owner, Admin, Engineer; changes",
        ["/api/members/hand-over"] = "Owner; changes",
        ["/api/members/support/grant"] = "Owner, Admin; changes",
        ["/api/members/device/approve"] = "Owner, Admin, Engineer; unscoped; changes",
        ["/api/members/device/revoke"] = "Owner, Admin, Engineer; unscoped; changes",
        ["/api/cli/end"] = "Any; changes",
        ["/api/account/restore-team"] = "Any; changes",
        ["/api/account/purge-team-now"] = "Any; changes",
    };

    private const string Here = "cloud/Tests/CustomerRoutesTests.cs";

    private static readonly (string Folder, string[] Pages, RouteEndpoint[] Routes)[] Services =
    [
        ("Server", ["web", "race"], Mapped<WebServer>()),
        ("SignIn", ["signin_web"], Mapped<SignInService>()),
    ];

    private static RouteEndpoint[] Mapped<TService>()
        where TService : class
    {
        using var factory = new WebApplicationFactory<TService>().WithWebHostBuilder(host =>
            host.UseSetting(UploadStorage.Variable, "example-raw").ConfigureTestServices(services =>
                services
                    .AddSingleton(Deployment.Staging)
                    .AddSingleton(MainDatabase.Open(new DatabaseSettings("localhost", "none", "none")))
                    .AddSingleton<IMailSender>(new RecordingMail())
                    .AddSingleton<IUploadStorage>(new UploadStorage(new HttpClient(), "example-raw", Deployment.Staging.WebOrigin))
            )
        );
        return
        [
            .. factory
                .Services.GetRequiredService<EndpointDataSource>()
                .Endpoints.OfType<RouteEndpoint>()
                .Where(route => route.Metadata.GetMetadata<ApiRoutes.PageChecked>() is not null),
        ];
    }

    private static Permission? MarkOf(RouteEndpoint route) => route.Metadata.GetMetadata<Permission>();

    // The list a declaration puts its route in, and the route's line there.
    private static string LineOf(string path, Permission mark) =>
        mark switch
        {
            { Kinds: Kinds.Device } => $"TheUploaders = \"{path}\"",
            { Why: { } why } => $"ForTheBrowser: [\"{path}\"] = BrowserOnly.{why},",
            { Issue: { } issue } => $"NoCommandYet: [\"{path}\"] = {issue},",
            _ => $"Commands: \"{path}\",",
        };

    private static string FileMapping(string folder, string path) =>
        Directory
            .GetFiles(Path.Combine(StatementScan.CloudFolder, folder), "*.cs")
            .Where(file => File.ReadAllText(file).Contains($"\"{path[ApiRoutes.PagesPrefix.Length..]}\"", StringComparison.Ordinal))
            .Select(file => $"cloud/{folder}/{Path.GetFileName(file)}")
            .FirstOrDefault($"cloud/{folder}");

    private static void None(IEnumerable<string> problems) => Assert.True(!problems.Any(), string.Join("\n\n", problems));

    [Fact]
    public void EveryCustomerRouteCarriesItsMark() =>
        None(
            from service in Services
            from route in service.Routes
            where MarkOf(route) is null
            let path = route.RoutePattern.RawText!
            select $"""
            {FileMapping(service.Folder, path)}: {path} is mapped with no declaration. Add one to cloud/Data/Permissions.cs, which says who may ask and what for, and end its MapPost(...) with .WithMetadata(Permissions.NAME);
            A sign-in route that takes a pass is mapped by withPass.Map(Permissions.NAME, ...) instead, which checks the pass.
            Then add it to one of the lists in {Here}: Commands, NoCommandYet, or ForTheBrowser (by a ruling in #433).
            """
        );

    [Fact]
    public void EveryCustomerRouteIsInThePinnedListOfItsMark()
    {
        var pinned = Commands
            .Select(path => LineOf(path, new(Kinds.Browser | Kinds.Cli)))
            .Concat(ForTheBrowser.Select(pin => LineOf(pin.Key, new(Kinds.Browser, Why: pin.Value))))
            .Concat(NoCommandYet.Select(pin => LineOf(pin.Key, new(Kinds.Browser, Issue: pin.Value))))
            .Append(LineOf(TheUploaders, new(Kinds.Device)))
            .ToList();
        var marked = (
            from service in Services
            from route in service.Routes
            let mark = MarkOf(route)
            where mark is not null
            select LineOf(route.RoutePattern.RawText!, mark)
        ).ToList();

        None(
            marked.Except(pinned).Select(line => $"{Here}: a route's mark is not in its list. Add to {line}")
                .Concat(pinned.Except(marked).Select(line => $"{Here}: no mapped route has this mark. Take out of {line}"))
        );
        Assert.Equal(pinned.Count, marked.Count);
    }

    [Fact]
    public void EveryDeclarationHoldsTheRulesPinnedForItsRoute() =>
        Assert.Equal(
            Rules.Select(pin => $"{pin.Key}: {pin.Value}").Order(),
            from service in Services
            from route in service.Routes
            let asks = MarkOf(route)
            let rules = $"{asks.Members}{(asks.Unscoped ? "; unscoped" : "")}{(asks.Changes ? "; changes" : "")}"
            where rules != "Any"
            let line = $"{route.RoutePattern.RawText}: {rules}"
            orderby line
            select line
        );

    [Fact]
    public void ALinkedUploaderMayAskTheTwoUploadRoutesAlone() =>
        Assert.Equal(
            ["/api/upload/commit", "/api/upload/init"],
            from service in Services
            from route in service.Routes
            where MarkOf(route)?.Kinds.HasFlag(Kinds.Uploader) == true
            orderby route.RoutePattern.RawText
            select route.RoutePattern.RawText
        );

    [GeneratedRegex("""["'`](/api/[^"'`]*)["'`]""")]
    private static partial Regex Called();

    // Two paths are put together: the files' ends in its button's name, the race desk's in its request's.
    [GeneratedRegex(@"textContent = \{(?: (\w+): ""[^""]*"",?)+ \}\[action\]")]
    private static partial Regex Actions();

    [GeneratedRegex("""await request\("([^"]+)""")]
    private static partial Regex RaceRequests();

    private static IEnumerable<string> PathsOf(string path, string script) =>
        (
            path.EndsWith("/${action}", StringComparison.Ordinal) ? Actions().Match(script).Groups[1].Captures.Select(name => path.Replace("${action}", name.Value, StringComparison.Ordinal))
            : path.EndsWith('/') ? RaceRequests().Matches(script).Select(request => path + request.Groups[1].Value)
            : [path]
        ).DefaultIfEmpty(path);

    [Fact]
    public void APageCallsOnlyPathsItsServiceMaps()
    {
        foreach (var (folder, pages, routes) in Services.SelectMany(service => service.Pages.Select(pages => (service.Folder, pages, service.Routes))))
        {
            var calls = (
                from file in Directory.GetFiles(Path.Combine(StatementScan.CloudFolder, pages))
                where Path.GetExtension(file) is ".js" or ".ts" or ".tsx"
                let script = File.ReadAllText(file)
                from Match call in Called().Matches(script)
                from path in PathsOf(call.Groups[1].Value, script)
                select (File: Path.GetFileName(file), Path: path)
            ).ToList();

            Assert.NotEmpty(calls);
            None(
                calls
                    .Where(call => !routes.Any(route => route.RoutePattern.RawText == call.Path))
                    .Select(call => $"cloud/{pages}/{call.File} calls {call.Path}, which no file of cloud/{folder} maps.")
            );
        }
    }
}
