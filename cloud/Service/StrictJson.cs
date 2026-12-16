using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http;

namespace InfernoCloud.Service;

/// <summary>
/// How every service of ours reads JSON from outside (#434 B2): a request's body, and the answer
/// of another service. It is read by hand up to a cap and must hold exactly the record's
/// properties, each once, by its exact name, none null that is not allowed to be; anything else
/// reads as nothing, and the caller refuses it.
/// </summary>
public static class StrictJson
{
    /// <summary>The largest body read: an answer to a passkey ceremony with room to spare.</summary>
    public const int MaxBodyBytes = 16 * 1024;

    /// <summary>
    /// The options a service's JSON context is made with (<c>new SignInJson(StrictJson.Options())</c>):
    /// a new instance each time, since a context takes its options for itself.
    /// </summary>
    public static JsonSerializerOptions Options() =>
        new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            AllowDuplicateProperties = false,
        };

    /// <summary>
    /// A request's JSON, read up to the cap and with exactly the route's properties; null for
    /// anything else, a body that is not said to be JSON included.
    /// </summary>
    public static Task<T?> ReadAsync<T>(HttpRequest request, JsonTypeInfo<T> type, CancellationToken cancel)
        where T : class =>
        !request.HasJsonContentType() || request.ContentLength > MaxBodyBytes ? Task.FromResult<T?>(null) : ReadAsync(request.Body, type, cancel);

    /// <summary>JSON from <paramref name="body"/>, read up to the cap and no further; null for anything but the record.</summary>
    public static async Task<T?> ReadAsync<T>(Stream body, JsonTypeInfo<T> type, CancellationToken cancel)
        where T : class
    {
        var buffer = new byte[MaxBodyBytes + 1];
        var length = 0;
        while (length < buffer.Length && await body.ReadAsync(buffer.AsMemory(length), cancel) is > 0 and var read)
        {
            length += read;
        }

        if (length > MaxBodyBytes)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(buffer.AsSpan(0, length), type);
        }
        catch (JsonException)
        {
            // Malformed, a property missing, null or not the record's: the same plain refusal.
            return null;
        }
    }
}

/// <summary>An answer that refuses and says nothing of why: <c>{"error":"…"}</c>.</summary>
/// <param name="Error">The one word.</param>
public sealed record Refusal(string Error)
{
    /// <summary>The route's check refused the request (403).</summary>
    public static Refusal Forbidden { get; } = new("forbidden");

    /// <summary>The request, or what it asked for, was refused (400).</summary>
    public static Refusal Refused { get; } = new("refused");

    /// <summary>The database or another service could not be reached (503).</summary>
    public static Refusal Unavailable { get; } = new("unavailable");

    /// <summary>The service has as many requests of the kind in hand as it takes at once (503).</summary>
    public static Refusal Busy { get; } = new("busy");

    /// <summary>What was asked cannot be done now, and nothing was written; the answer says nothing of why (429).</summary>
    public static Refusal NotNow { get; } = new("not-now");
    /// <summary>The web app's session is not there or not good (401).</summary>
    public static Refusal SignedOut { get; } = new("signed-out");
}

/// <summary>An object with no properties: what a request that names nothing sends, and what an answer that says nothing more is.</summary>
public sealed record Nothing
{
    /// <summary>The one value.</summary>
    public static Nothing Value { get; } = new();
}

/// <summary>The web app's server, at the sign-in service's token route: the one-time code and the PKCE verifier.</summary>
public sealed record TokenRequest(string Code, string Verifier);

/// <summary>The sign-in service's answer at its token route: the sign-in's token, given out this once.</summary>
public sealed record TokenAnswer(string Token);

/// <summary>The web app's server, at the sign-in service's revocation route: a sign-in's token.</summary>
public sealed record RevokeRequest(string Token);

/// <summary>
/// What the services' routes and the calls between them share, read and written strictly
/// (<see cref="StrictJson.Options"/>).
/// </summary>
[JsonSerializable(typeof(Refusal))]
[JsonSerializable(typeof(Nothing))]
[JsonSerializable(typeof(TokenRequest))]
[JsonSerializable(typeof(TokenAnswer))]
[JsonSerializable(typeof(RevokeRequest))]
public sealed partial class ApiJson : JsonSerializerContext
{
    /// <summary>The context, with the strict options.</summary>
    public static ApiJson Strict { get; } = new(StrictJson.Options());
}
