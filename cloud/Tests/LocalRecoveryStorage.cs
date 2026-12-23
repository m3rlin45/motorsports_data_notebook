using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using InfernoCloud.SignIn;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace InfernoCloud.Tests;

/// <summary>
/// The local rehearsal's Storage JSON API. It retains the actual bytes uploaded by the
/// production writer and serves them to the recovery reader over loopback HTTP. The
/// emulator represents just the two ledger buckets, metadata tokens, create-only uploads
/// and paginated, generation-pinned inventory reads. All transport overrides live here.
/// </summary>
internal sealed class LocalRecoveryStorage : IAsyncDisposable
{
    public const string Bucket = "independent-ledger";
    public const string SourceBucket = "primary-ledger";

    private const string MetadataPath = "/computeMetadata/v1/instance/service-accounts/default/token";
    private const string UploadRoot = "/upload/storage/v1/b/";
    private const string ReadRoot = "/storage/v1/b/";

    private readonly WebApplication app;
    private readonly Uri endpoint;
    private readonly Objects state;

    private LocalRecoveryStorage(WebApplication app, Uri endpoint, Objects state)
    {
        this.app = app;
        this.endpoint = endpoint;
        this.state = state;
    }

    public bool RejectIntents
    {
        get => state.RejectIntents;
        set => state.RejectIntents = value;
    }

    public bool RejectConfirmations
    {
        get => state.RejectConfirmations;
        set => state.RejectConfirmations = value;
    }

    public static async Task<LocalRecoveryStorage> StartAsync(CancellationToken cancel)
    {
        var state = new Objects();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        app.Run(state.AnswerAsync);
        try
        {
            await app.StartAsync(cancel);
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            return new LocalRecoveryStorage(app, new Uri(address), state);
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    public StorageSecurityLedger Writer() =>
        new(new StorageOperatorLog(SourceBucket, new LocalTransport(endpoint)), new StorageOperatorLog(Bucket, new LocalTransport(endpoint)));

    public IReadOnlyDictionary<string, byte[]> Uploaded(string bucket) => state.Uploaded(bucket);

    public HttpClient Reader()
    {
        var client = new HttpClient(new LocalTransport(endpoint));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", state.ReaderToken);
        return client;
    }

    public ValueTask DisposeAsync() => app.DisposeAsync();

    // Accept only the known Google metadata and Storage URLs and rewrite them before
    // the request reaches any HTTP transport. Disable proxies and redirects as well
    // so every request, including malformed requests and failures, stays local.
    private sealed class LocalTransport(Uri endpoint) : DelegatingHandler(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri;
            if (
                uri is null
                || !uri.IsAbsoluteUri
                || !uri.IsDefaultPort
                || uri.UserInfo.Length != 0
                || uri.Fragment.Length != 0
                || !(
                    uri.AbsoluteUri == StorageOperatorLog.MetadataToken
                    || (
                        uri.Scheme == "https" && uri.Host == "storage.googleapis.com"
                        && (uri.AbsolutePath.StartsWith(UploadRoot, StringComparison.Ordinal) || uri.AbsolutePath.StartsWith(ReadRoot, StringComparison.Ordinal))
                    )
                )
            )
            {
                throw new InvalidOperationException("The local recovery test attempted an unexpected storage request.");
            }

            request.RequestUri = new Uri(endpoint.GetLeftPart(UriPartial.Authority) + uri.PathAndQuery);
            request.Headers.Host = null;
            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed record StoredObject(string Name, string Generation, byte[] Contents);

    private sealed class Objects
    {
        private readonly string writerToken = Guid.NewGuid().ToString("N");
        public string ReaderToken { get; } = Guid.NewGuid().ToString("N");

        private readonly ConcurrentDictionary<(string Bucket, string Name), StoredObject> objects = new();
        private long nextGeneration;

        public volatile bool RejectIntents;
        public volatile bool RejectConfirmations;

        public IReadOnlyDictionary<string, byte[]> Uploaded(string bucket) =>
            objects.Where(pair => pair.Key.Bucket == bucket)
                .ToDictionary(pair => pair.Key.Name, pair => pair.Value.Contents.ToArray(), StringComparer.Ordinal);

        public async Task AnswerAsync(HttpContext context)
        {
            // Read the escaped path directly. Object names contain slash characters that
            // are encoded by the writer and reader and must be decoded exactly once.
            var path = context.Features.Get<IHttpRequestFeature>()!.RawTarget.Split('?', 2)[0];
            if (path == MetadataPath && HttpMethods.IsGet(context.Request.Method))
            {
                if (context.Request.Headers["Metadata-Flavor"] != "Google" || context.Request.Query["scopes"] != StorageOperatorLog.StorageScope)
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }

                await context.Response.WriteAsJsonAsync(new { access_token = writerToken }, context.RequestAborted);
            }
            else if (HttpMethods.IsPost(context.Request.Method) && path.StartsWith(UploadRoot, StringComparison.Ordinal))
            {
                if (context.Request.Headers.Authorization != $"Bearer {writerToken}")
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }

                var bucket = path[UploadRoot.Length..];
                if (bucket is not (Bucket + "/o" or SourceBucket + "/o"))
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }

                await UploadAsync(context, bucket[..^2]);
            }
            else if (HttpMethods.IsGet(context.Request.Method) && path.StartsWith(ReadRoot, StringComparison.Ordinal))
            {
                if (context.Request.Headers.Authorization != $"Bearer {ReaderToken}")
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }

                var root = ReadRoot + Bucket + "/o";
                if (path == root)
                {
                    await ListAsync(context);
                }
                else if (path.StartsWith(root + "/", StringComparison.Ordinal))
                {
                    await DownloadAsync(context, Uri.UnescapeDataString(path[(root.Length + 1)..]));
                }
                else
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                }
            }
            else
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
            }
        }

        private async Task UploadAsync(HttpContext context, string bucket)
        {
            var query = context.Request.Query;
            if (query["uploadType"] != "media" || query["ifGenerationMatch"] != "0" || query["name"].Count != 1 || string.IsNullOrEmpty(query["name"][0]))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            var name = query["name"][0]!;
            if (bucket == Bucket && (
                (RejectIntents && name.Contains("/intent-", StringComparison.Ordinal))
                || (RejectConfirmations && name.Contains("/committed-", StringComparison.Ordinal))))
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return;
            }

            using var contents = new MemoryStream();
            await context.Request.Body.CopyToAsync(contents, context.RequestAborted);
            var stored = new StoredObject(name, Interlocked.Increment(ref nextGeneration).ToString(CultureInfo.InvariantCulture), contents.ToArray());
            if (!objects.TryAdd((bucket, name), stored))
            {
                context.Response.StatusCode = StatusCodes.Status412PreconditionFailed;
                return;
            }

            await context.Response.WriteAsJsonAsync(new { name, generation = stored.Generation }, context.RequestAborted);
        }

        private async Task ListAsync(HttpContext context)
        {
            const int pageSize = 2;
            var query = context.Request.Query;
            if (query["prefix"] != "security/" || query["fields"] != "items(name,generation),nextPageToken")
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            var matching = objects.Where(pair => pair.Key.Bucket == Bucket && pair.Key.Name.StartsWith("security/", StringComparison.Ordinal))
                .Select(pair => pair.Value).OrderBy(item => item.Name, StringComparer.Ordinal).ToArray();
            var offset = 0;
            if (
                query.ContainsKey("pageToken")
                && (!int.TryParse(query["pageToken"], NumberStyles.None, CultureInfo.InvariantCulture, out offset) || offset <= 0 || offset >= matching.Length)
            )
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            var items = matching.Skip(offset).Take(pageSize).Select(item => new { name = item.Name, generation = item.Generation }).ToArray();
            var next = offset + items.Length;
            await context.Response.WriteAsJsonAsync(
                new { items, nextPageToken = next < matching.Length ? next.ToString(CultureInfo.InvariantCulture) : null },
                context.RequestAborted
            );
        }

        private async Task DownloadAsync(HttpContext context, string name)
        {
            if (
                context.Request.Query["alt"] != "media"
                || !objects.TryGetValue((Bucket, name), out var stored)
                || context.Request.Query["generation"] != stored.Generation
            )
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            context.Response.ContentType = "application/json";
            await context.Response.Body.WriteAsync(stored.Contents, context.RequestAborted);
        }
    }
}
