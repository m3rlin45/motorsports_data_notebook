using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using InfernoCloud.Service;

namespace InfernoCloud.Master;

/// <summary>
/// Who Identity-Aware Proxy let through: the identity of a request's assertion, and nothing the
/// request says of itself.
/// </summary>
/// <param name="Email">The Google identity's address, as IAP signed it.</param>
/// <param name="Subject">IAP's stable id of the identity.</param>
public sealed record IapCaller(string Email, string Subject)
{
    /// <summary>A service account's identity (the pipeline's, for its check), not a person's.</summary>
    public bool IsServiceAccount => Email.EndsWith(".gserviceaccount.com", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The check of IAP's signed assertion (#434 B9; slice 8, piece B2), the condition before the master
/// tool has any power: every request carries the JWT IAP signs for it, in
/// <c>x-goog-iap-jwt-assertion</c>, and the tool takes the caller from it alone. IAP holds the
/// service's every ingress; the assertion is what a request that came round IAP (IAP turned off by
/// mistake, a grant that lets a caller reach the service directly) cannot make. Checked as
/// Google's page on signed headers says (<c>iap/docs/signed-headers-howto</c>): the header names
/// ES256 and a key of IAP's published set; the signature is that key's; the issuer is IAP; the
/// audience is the service's own (<see cref="Deployment.MasterIapAudience"/>); it was issued no
/// later than now and has not expired, 30 seconds of skew allowed either way; and it lasts no longer
/// than IAP's ten minutes and the skew. A service account (the pipeline's, which passes IAP for the
/// deploy's check) is let through to <c>/health</c> and <c>/version</c> alone.
/// </summary>
public static class IapAssertion
{
    /// <summary>The header IAP puts its assertion in, which it strips from what a client sends.</summary>
    public const string Header = "x-goog-iap-jwt-assertion";

    /// <summary>IAP's issuer.</summary>
    public const string Issuer = "https://cloud.google.com/iap";

    /// <summary>The skew allowed between IAP's clock and the service's, either way.</summary>
    public static readonly TimeSpan Skew = TimeSpan.FromSeconds(30);

    /// <summary>The longest an assertion of IAP's lasts: ten minutes, and the skew at each end.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromMinutes(10) + Skew + Skew;

    /// <summary>The longest header taken: an assertion is under a kilobyte.</summary>
    private const int LongestToken = 8192;

    /// <summary>The routes a service account may ask: the pipeline's two.</summary>
    private static readonly string[] PipelineRoutes = ["/health", "/version"];

    /// <summary>
    /// The caller of a request's assertion, or null and why it is refused. The reason goes to the
    /// log and never to the caller; it names no address.
    /// </summary>
    /// <exception cref="HttpRequestException">IAP's keys could not be fetched.</exception>
    public static async Task<(IapCaller? Caller, string Why)> VerifyAsync(
        string? token,
        string audience,
        DateTimeOffset now,
        IIapKeys keys,
        CancellationToken cancel
    )
    {
        if (string.IsNullOrEmpty(token))
        {
            return (null, "no assertion");
        }

        if (token.Length > LongestToken)
        {
            return (null, "an assertion too long");
        }

        var parts = token.Split('.');
        if (parts.Length != 3 || Decoded(parts[0]) is not { } headerBytes || Decoded(parts[1]) is not { } payloadBytes || Decoded(parts[2]) is not { } signature)
        {
            return (null, "not a signed JWT");
        }

        using var header = Parsed(headerBytes);
        using var payload = Parsed(payloadBytes);
        if (header is null || payload is null)
        {
            return (null, "not a signed JWT");
        }

        if (Text(header.RootElement, "alg") != "ES256")
        {
            return (null, "not signed with ES256");
        }

        if (Text(header.RootElement, "kid") is not { Length: > 0 } kid)
        {
            return (null, "no key named");
        }

        if (await keys.KeyAsync(kid, cancel) is not { } key)
        {
            return (null, "a key that is not IAP's");
        }

        var signed = Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]);
        if (signature.Length != 64 || !key.VerifyData(signed, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
        {
            return (null, "a signature that is not the key's");
        }

        var claims = payload.RootElement;
        if (Text(claims, "iss") != Issuer)
        {
            return (null, "not issued by IAP");
        }

        if (Text(claims, "aud") != audience)
        {
            return (null, "another audience's");
        }

        if (Seconds(claims, "exp") is not { } expires || Seconds(claims, "iat") is not { } issued)
        {
            return (null, "no times");
        }

        if (now > expires + Skew)
        {
            return (null, "expired");
        }

        if (issued > now + Skew)
        {
            return (null, "issued later than now");
        }

        if (expires - issued > Longest)
        {
            return (null, "longer than IAP's assertions last");
        }

        if (Text(claims, "email") is not { Length: > 0 } email || Text(claims, "sub") is not { Length: > 0 } subject)
        {
            return (null, "no identity");
        }

        return (new IapCaller(email, subject), "");
    }

    /// <summary>
    /// Every request of the service goes through the check, before its route: one refused, or a
    /// service account's anywhere but the pipeline's two routes, is answered 403 with nothing
    /// more, and the caller of one taken is in <see cref="CallerOf"/>.
    /// </summary>
    public static void UseIapAssertion(this WebApplication app, string audience)
    {
        var keys = app.Services.GetRequiredService<IIapKeys>();
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(IapAssertion));
        app.Use(
            async (HttpContext http, RequestDelegate next) =>
            {
                IapCaller? caller;
                string why;
                try
                {
                    (caller, why) = await VerifyAsync(http.Request.Headers[Header], audience, DateTimeOffset.UtcNow, keys, http.RequestAborted);
                }
                catch (HttpRequestException failed)
                {
                    logger.LogError(failed, "IAP's keys could not be fetched; the request is not taken.");
                    Refuse(http, StatusCodes.Status503ServiceUnavailable);
                    return;
                }

                if (caller is null)
                {
                    logger.LogWarning("A request without IAP's assertion was refused: {Why}.", why);
                    Refuse(http, StatusCodes.Status403Forbidden);
                    return;
                }

                if (caller.IsServiceAccount && !(HttpMethods.IsGet(http.Request.Method) && PipelineRoutes.Contains(http.Request.Path.Value ?? "", StringComparer.Ordinal)))
                {
                    logger.LogWarning("A service account's request was refused: it may ask the pipeline's two routes alone.");
                    Refuse(http, StatusCodes.Status403Forbidden);
                    return;
                }

                http.Items[typeof(IapCaller)] = caller;
                await next(http);
            }
        );
    }

    /// <summary>The caller IAP let through to this request; null where the check is off (a desk).</summary>
    public static IapCaller? CallerOf(HttpContext http) => http.Items.TryGetValue(typeof(IapCaller), out var caller) ? caller as IapCaller : null;

    private static void Refuse(HttpContext http, int status)
    {
        http.Response.StatusCode = status;
        http.Response.Headers.CacheControl = "no-store";
    }

    private static byte[]? Decoded(string part)
    {
        if (part.Length == 0)
        {
            return null;
        }

        try
        {
            return Base64Url.DecodeFromChars(part);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static JsonDocument? Parsed(byte[] json)
    {
        try
        {
            var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                return document;
            }

            document.Dispose();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement claims, string name) =>
        claims.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static DateTimeOffset? Seconds(JsonElement claims, string name) =>
        claims.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var seconds)
            && seconds is > 0 and < 253402300799
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;
}

/// <summary>IAP's public keys, by their ids.</summary>
public interface IIapKeys
{
    /// <summary>The key of the id, or null where IAP publishes none by it.</summary>
    /// <exception cref="HttpRequestException">The keys could not be fetched.</exception>
    ValueTask<ECDsa?> KeyAsync(string kid, CancellationToken cancel);
}

/// <summary>A set of IAP's keys in the JWK form Google publishes them in, as parsed.</summary>
public static class IapKeySet
{
    /// <summary>The P-256 keys of a JWK set, by id; a key of any other kind is left out, and a document that is not a set has none.</summary>
    public static Dictionary<string, ECDsa> Parse(string json)
    {
        var keys = new Dictionary<string, ECDsa>(StringComparer.Ordinal);
        using var set = JsonDocument.Parse(json);
        if (set.RootElement.ValueKind != JsonValueKind.Object || !set.RootElement.TryGetProperty("keys", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return keys;
        }

        foreach (var key in list.EnumerateArray())
        {
            if (key.ValueKind != JsonValueKind.Object || Text(key, "kty") != "EC" || Text(key, "crv") != "P-256" || Text(key, "kid") is not { Length: > 0 } kid)
            {
                continue;
            }

            if (Bytes(key, "x") is not { Length: 32 } x || Bytes(key, "y") is not { Length: 32 } y)
            {
                continue;
            }

            try
            {
                keys[kid] = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = x, Y = y } });
            }
            catch (CryptographicException)
            {
                // Not a point of the curve: left out.
            }
        }

        return keys;
    }

    private static string? Text(JsonElement key, string name) =>
        key.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static byte[]? Bytes(JsonElement key, string name)
    {
        try
        {
            return Text(key, name) is { } text ? Base64Url.DecodeFromChars(text) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

/// <summary>
/// IAP's keys as Google publishes them (<see cref="Address"/>), fetched when first asked for and
/// again after an hour, or when an assertion names an id the set has not got (IAP turns its keys
/// over), at most once a minute.
/// </summary>
public sealed class GoogleIapKeys(HttpClient http, TimeProvider? clock = null) : IIapKeys
{
    /// <summary>Where Google publishes IAP's keys in JWK form.</summary>
    public const string Address = "https://www.gstatic.com/iap/verify/public_key-jwk";

    private static readonly TimeSpan Kept = TimeSpan.FromHours(1);
    private static readonly TimeSpan Between = TimeSpan.FromMinutes(1);

    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private readonly SemaphoreSlim fetching = new(1, 1);
    private volatile IReadOnlyDictionary<string, ECDsa> keys = new Dictionary<string, ECDsa>();
    private DateTimeOffset fetchedAt = DateTimeOffset.MinValue;
    private DateTimeOffset triedAt = DateTimeOffset.MinValue;

    /// <remarks>
    /// Google is asked at most once a minute, whether the set is stale, lacks the id, or failed the
    /// last time; in between, a stale set throws and an id it lacks is null.
    /// </remarks>
    public async ValueTask<ECDsa?> KeyAsync(string kid, CancellationToken cancel)
    {
        var now = time.GetUtcNow();
        if (keys.TryGetValue(kid, out var key) && now - fetchedAt < Kept)
        {
            return key;
        }

        await fetching.WaitAsync(cancel);
        try
        {
            now = time.GetUtcNow();
            var stale = now - fetchedAt >= Kept;
            if ((stale || !keys.ContainsKey(kid)) && now - triedAt >= Between)
            {
                triedAt = now;
                keys = await FetchAsync(cancel);
                fetchedAt = now;
            }
            else if (stale)
            {
                throw new HttpRequestException("IAP's keys are out of date, and Google was asked for them less than a minute ago.");
            }

            return keys.TryGetValue(kid, out key) ? key : null;
        }
        finally
        {
            fetching.Release();
        }
    }

    /// <summary>
    /// The set as Google publishes it now; any failure, the client's timeout and a set with no key
    /// included, as <see cref="HttpRequestException"/>, so the set kept is not replaced.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, ECDsa>> FetchAsync(CancellationToken cancel)
    {
        try
        {
            using var answer = await http.GetAsync(Address, cancel);
            answer.EnsureSuccessStatusCode();
            var set = IapKeySet.Parse(await answer.Content.ReadAsStringAsync(cancel));
            return set.Count > 0 ? set : throw new HttpRequestException("IAP's key set had no P-256 key.");
        }
        catch (JsonException failed)
        {
            throw new HttpRequestException("IAP's keys were not a JWK set.", failed);
        }
        catch (TaskCanceledException failed) when (!cancel.IsCancellationRequested)
        {
            throw new HttpRequestException("Google did not answer for IAP's keys in time.", failed);
        }
    }
}
