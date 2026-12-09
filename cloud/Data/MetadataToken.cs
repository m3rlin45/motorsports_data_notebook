using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace InfernoCloud.Data;

/// <summary>
/// The program's own service account's token, which is its database password (#434 B10; #433,
/// ruling 76): asked of the metadata server that Cloud Run gives every container, and kept until
/// shortly before it ends. No key and no stored password exist.
/// </summary>
/// <remarks>
/// It is asked for when a connection is opened and never on a timer: a service has no CPU between
/// requests, so a timer would hand a stale token to the first connection after a quiet hour.
/// The token is asked for with the one scope that signs in to a database, so that what is sent as
/// a password opens nothing else.
/// </remarks>
public sealed class MetadataToken : IDisposable
{
    /// <summary>The metadata server, as every container on Google Cloud reaches it.</summary>
    public static readonly Uri MetadataServer = new("http://metadata.google.internal/");

    private const string Path =
        "computeMetadata/v1/instance/service-accounts/default/token"
        + "?scopes=https://www.googleapis.com/auth/sqlservice.login";

    /// <summary>A token is not handed out in its last minutes: a sign-in started then could outlast it.</summary>
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(5);

    private readonly HttpClient http;
    private readonly TimeProvider clock;
    private readonly SemaphoreSlim gate = new(1, 1);
    private string? token;
    private DateTimeOffset goodUntil;

    /// <param name="server">The metadata server; a stand-in in the tests.</param>
    /// <param name="clock">The clock; a stand-in in the tests.</param>
    public MetadataToken(Uri? server = null, TimeProvider? clock = null)
    {
        http = new HttpClient { BaseAddress = server ?? MetadataServer, Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.Add("Metadata-Flavor", "Google");
        this.clock = clock ?? TimeProvider.System;
    }

    /// <summary>The token to sign in with now.</summary>
    public async ValueTask<string> GetAsync(CancellationToken cancel)
    {
        await gate.WaitAsync(cancel);
        try
        {
            if (token is null || clock.GetUtcNow() >= goodUntil)
            {
                var answer =
                    await http.GetFromJsonAsync(Path, MetadataJson.Default.TokenAnswer, cancel)
                    ?? throw new InvalidOperationException("The metadata server answered no token.");
                token = answer.AccessToken;
                goodUntil = clock.GetUtcNow() + TimeSpan.FromSeconds(answer.ExpiresIn) - Margin;
            }

            return token;
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose()
    {
        http.Dispose();
        gate.Dispose();
    }
}

internal sealed record TokenAnswer(
    [property: JsonPropertyName("access_token")] string AccessToken,
    [property: JsonPropertyName("expires_in")] int ExpiresIn
);

[JsonSerializable(typeof(TokenAnswer))]
internal sealed partial class MetadataJson : JsonSerializerContext;
