#if DEBUG
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using InfernoCloud.Service;
using InfernoCloud.TestTool;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace InfernoCloud.Tests;

// The acceptance run with its real browser step (#979): Chrome, told that staging's names are ports of this machine,
// where the pages are served with Hosting's headers in front of the services. It needs Node and a Chrome, which
// INFERNO_TEST_CHROME names, and is skipped without. That the bucket's own rules let the page in is for staging to
// show: here they are written out again (infra/modules/platform/raw.tf).
[Collection(DatabaseCollection.Name)]
public sealed class BrowserTests(TestCluster cluster) : IAsyncDisposable
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("browser-");
    private readonly List<WebApplication> fronts = [];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AChromeEnrolsByTheLinkIsHandedOverAndUploadsFromThePage(bool uploads)
    {
        var chrome = Environment.GetEnvironmentVariable("INFERNO_TEST_CHROME");
        Assert.SkipWhen(string.IsNullOrEmpty(chrome), "INFERNO_TEST_CHROME names no Chrome.");
        await World.DeployAsync(cluster, Cancel);
        await using var site = new StagingSite(cluster, uploads);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = new CertificateRequest("CN=staging", key, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var pin = Convert.ToBase64String(SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()));
        var web = await FrontAsync(site, certificate, Staging.WebOrigin, "web");
        var signIn = await FrontAsync(site, certificate, Staging.SignInOrigin, "signin_web");
        var storage = await FrontAsync(site, certificate, StorageStandIn.Origin, null);
        var told = Script(
            "chrome",
            $"""
            exec '{chrome}' --no-sandbox --ignore-certificate-errors-spki-list='{pin}' --host-resolver-rules='{web},{signIn},{storage}' "$@"
            """
        );
        site.Browse = new Browser(Script("node", $"CHROME='{told}' exec node \"$@\"")).VisitAsync;

        var (exit, said) = await site.RunAsync("acceptance");

        Assert.True(exit == 0, said);
        Assert.Contains("passed browser: a member enrolled by the link and is signed in to the web app.", said, StringComparison.Ordinal);
        Assert.Contains(uploads ? "passed browser-upload: file" : "skipped browser-upload", said, StringComparison.Ordinal);
    }

    private string Script(string name, string body)
    {
        var path = Path.Combine(folder.FullName, name);
        File.WriteAllText(path, $"#!/bin/sh\n{body}\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }

    // One of staging's names on a port of its own, and Chrome's rule that leads there.
    private async Task<string> FrontAsync(StagingSite site, X509Certificate2 certificate, string origin, string? pages)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, port => port.UseHttps(certificate)));
        var front = builder.Build();
        fronts.Add(front);
        if (pages is not null)
        {
            front.UseLocalPages(Path.Combine(AppContext.BaseDirectory, "cloud", pages));
        }

        front.Run(context => pages is null && HttpMethods.IsOptions(context.Request.Method) ? Allow(context) : PassAsync(site, origin, pages is null, context));
        await front.StartAsync(Cancel);
        var port = new Uri(front.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()).Port;
        return $"MAP {new Uri(origin).Host} 127.0.0.1:{port}";
    }

    private static Task Allow(HttpContext context)
    {
        if (context.Request.Headers.Origin == Staging.WebOrigin)
        {
            context.Response.Headers.AccessControlAllowOrigin = Staging.WebOrigin;
            context.Response.Headers.AccessControlAllowMethods = "PUT";
            context.Response.Headers.AccessControlAllowHeaders = "Content-Type, Content-Range";
            context.Response.Headers.AccessControlExposeHeaders = "Content-Type, Content-Range, Range";
        }

        return Task.CompletedTask;
    }

    private static async Task PassAsync(StagingSite site, string origin, bool crosses, HttpContext context)
    {
        using var body = new MemoryStream();
        await context.Request.Body.CopyToAsync(body, context.RequestAborted);
        using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), $"{origin}{context.Request.Path}{context.Request.QueryString}") { Content = new ByteArrayContent(body.ToArray()) };
        foreach (var (name, values) in context.Request.Headers.Where(each => each.Key != "Host"))
        {
            if (!request.Headers.TryAddWithoutValidation(name, values.AsEnumerable()))
            {
                request.Content.Headers.TryAddWithoutValidation(name, values.AsEnumerable());
            }
        }

        using var response = await site.AnswerAsync(request, context.RequestAborted);
        context.Response.StatusCode = (int)response.StatusCode;
        foreach (var (name, values) in response.Headers.Concat(response.Content.Headers).Where(each => each.Key != "Transfer-Encoding"))
        {
            context.Response.Headers[name] = values.ToArray();
        }

        if (crosses)
        {
            await Allow(context);
        }

        await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var front in fronts)
        {
            await front.DisposeAsync();
        }

        folder.Delete(recursive: true);
    }
}
#endif
