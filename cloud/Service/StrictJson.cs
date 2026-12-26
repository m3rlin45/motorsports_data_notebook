using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http;

namespace InfernoCloud.Service;

// How every service of ours reads JSON from outside (#434 B2): a request's body, and the answer of another
// service. It is read by hand up to a cap and must hold exactly the record's properties, each once, by its exact
// name, none null that is not allowed to be; anything else reads as nothing, and the caller refuses it.
public static class StrictJson
{
    public const int MaxBodyBytes = 16 * 1024;

    public static JsonSerializerOptions Options() =>
        new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            AllowDuplicateProperties = false,
        };

    public static Task<T?> ReadAsync<T>(HttpRequest request, JsonTypeInfo<T> type, CancellationToken cancel, int limit = MaxBodyBytes)
        where T : class =>
        !request.HasJsonContentType() || request.ContentLength > limit ? Task.FromResult<T?>(null) : ReadAsync(request.Body, type, cancel, limit);

    public static async Task<T?> ReadAsync<T>(Stream body, JsonTypeInfo<T> type, CancellationToken cancel, int limit = MaxBodyBytes)
        where T : class
    {
        var buffer = new byte[limit + 1];
        var length = 0;
        while (length < buffer.Length && await body.ReadAsync(buffer.AsMemory(length), cancel) is > 0 and var read)
        {
            length += read;
        }

        if (length > limit)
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

public sealed record Refusal(string Error)
{
    public static Refusal Forbidden { get; } = new("forbidden");

    public static Refusal Refused { get; } = new("refused");

    public static Refusal Unavailable { get; } = new("unavailable");

    public static Refusal Busy { get; } = new("busy");

    public static Refusal NotNow { get; } = new("not-now");
    public static Refusal SignedOut { get; } = new("signed-out");
}

public sealed record Nothing
{
    public static Nothing Value { get; } = new();
}

public sealed record TokenRequest(string Code, string Verifier);

/// <param name="Team">The team a linked program acts in; left out of a browser's, as its name is.</param>
public sealed record TokenAnswer(
    string Token,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? Team = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TeamName = null
);

public sealed record RevokeRequest(string Token);

[JsonSerializable(typeof(Refusal))]
[JsonSerializable(typeof(Nothing))]
[JsonSerializable(typeof(TokenRequest))]
[JsonSerializable(typeof(TokenAnswer))]
[JsonSerializable(typeof(RevokeRequest))]
public sealed partial class ApiJson : JsonSerializerContext
{
    public static ApiJson Strict { get; } = new(StrictJson.Options());
}
