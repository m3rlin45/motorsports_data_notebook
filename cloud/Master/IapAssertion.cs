using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using InfernoCloud.Service;

namespace InfernoCloud.Master;

public sealed record IapCaller(string Email, string Subject)
{
    private const string GoogleSubjectPrefix = "accounts.google.com:";

    public bool IsServiceAccount =>
        Email.EndsWith(".gserviceaccount.com", StringComparison.OrdinalIgnoreCase)
        || Email.EndsWith("@gserviceaccount.com", StringComparison.OrdinalIgnoreCase);

    // Who may operate the master tool: a person, and on staging alone a service account too (#976). Asked as
    // "is this staging", so that production, a desk and an environment that is not named refuse it.
    public bool MayOperate(Deployment? here) => IsGoogleIdentity && (!IsServiceAccount || here == Deployment.Staging);

    // The managed IAP client admits Google accounts. Other signed subject realms, such as
    // Workforce Identity Federation and Identity Platform, must not acquire operator access.
    private bool IsGoogleIdentity =>
        Subject.StartsWith(GoogleSubjectPrefix, StringComparison.Ordinal)
        && Subject.Length > GoogleSubjectPrefix.Length
        && Subject.AsSpan(GoogleSubjectPrefix.Length).IndexOfAnyExceptInRange('0', '9') < 0
        && MailAddresses.IsPlain(Email);
}

// The check of IAP's signed assertion (#434 B9; slice 8, piece B2), the condition before the master tool has any
// power: every request carries the JWT IAP signs for it, in `x-goog-iap-jwt-assertion`, and the tool takes the
// caller from it alone. IAP holds the service's every ingress; the assertion is what a request that came round IAP
// (IAP turned off by mistake, a grant that lets a caller reach the service directly) cannot make. Checked as
// Google's page on signed headers says (`iap/docs/signed-headers-howto`): the header names ES256 and a key of
// IAP's published set; the signature is that key's; the issuer is IAP; the audience is the service's own
// (`Deployment.MasterIapAudience`); it was issued no later than now and has not expired, 30 seconds of skew
// allowed either way; and it lasts no longer than IAP's ten minutes and the skew. A service account is an operator on
// staging (`IapCaller.MayOperate`); elsewhere it (the pipeline's, which passes IAP for the deploy's check) is let
// through to `/health` and `/version` alone.
public static class IapAssertion
{
    public const string Header = "x-goog-iap-jwt-assertion";

    public const string Issuer = "https://cloud.google.com/iap";

    public static readonly TimeSpan Skew = TimeSpan.FromSeconds(30);

    public static readonly TimeSpan Longest = TimeSpan.FromMinutes(10) + Skew + Skew;

    private const int LongestToken = 8192;

    private static readonly string[] PipelineRoutes = ["/health", "/version"];

    // The caller of a request's assertion, or null and why it is refused. The reason goes to the log and never to
    // the caller; it names no address. HttpRequestException: IAP's keys could not be fetched.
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

        if (expires <= issued || expires - issued > Longest)
        {
            return (null, "outside the lifetime of IAP's assertions");
        }

        if (Text(claims, "email") is not { Length: > 0 } email || Text(claims, "sub") is not { Length: > 0 } subject)
        {
            return (null, "no identity");
        }

        return (new IapCaller(email, subject), "");
    }

    public static void UseIapAssertion(this WebApplication app, Deployment deployment, string audience)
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

                var pipelineProbe = caller.IsServiceAccount
                    && HttpMethods.IsGet(http.Request.Method)
                    && PipelineRoutes.Contains(http.Request.Path.Value ?? "", StringComparer.Ordinal);
                if (!caller.MayOperate(deployment) && !pipelineProbe)
                {
                    logger.LogWarning("An IAP request whose identity may not operate the master tool was refused.");
                    Refuse(http, StatusCodes.Status403Forbidden);
                    return;
                }

                http.Items[typeof(IapCaller)] = caller;
                await next(http);
            }
        );
    }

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

public interface IIapKeys
{
    ValueTask<ECDsa?> KeyAsync(string kid, CancellationToken cancel);
}

public static class IapKeySet
{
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

public sealed class GoogleIapKeys(HttpClient http, TimeProvider? clock = null) : IIapKeys
{
    public const string Address = "https://www.gstatic.com/iap/verify/public_key-jwk";

    private static readonly TimeSpan Kept = TimeSpan.FromHours(1);
    private static readonly TimeSpan Between = TimeSpan.FromMinutes(1);

    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private readonly SemaphoreSlim fetching = new(1, 1);
    private volatile IReadOnlyDictionary<string, ECDsa> keys = new Dictionary<string, ECDsa>();
    private DateTimeOffset fetchedAt = DateTimeOffset.MinValue;
    private DateTimeOffset triedAt = DateTimeOffset.MinValue;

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
