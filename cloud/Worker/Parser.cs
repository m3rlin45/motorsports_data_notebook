using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.Worker;

public abstract record ParserReply
{
    public sealed record Rejected(string Reason) : ParserReply;

    public sealed record Parsed(ParsedRecording Row) : ParserReply;
}

/// <summary>The parser uploads one recording directly. Only its bounded declaration comes back here.</summary>
public sealed partial class Parser(HttpClient http, IGoogleIdentity identity, string address)
{
    public async Task<ParserReply> ParseAsync(string link, string put, string laps, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, address)
        {
            Content = GoogleApi.Json(new JsonObject { ["url"] = link, ["put"] = put, ["laps"] = laps }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await identity.IdentityTokenAsync(address, cancel));
        using var reply = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        if (!reply.IsSuccessStatusCode)
        {
            throw new AttemptFailed($"The parser answered {(int)reply.StatusCode}.");
        }

        await reply.Content.LoadIntoBufferAsync(4 << 20, cancel);
        return Read(await reply.Content.ReadAsByteArrayAsync(cancel));
    }

    public static ParserReply Read(ReadOnlyMemory<byte> reply)
    {
        try
        {
            using var document = JsonDocument.Parse(reply);
            var result = document.RootElement;
            var recordings = result.GetProperty("recordings");
            if (Text(result, "status") == "rejected")
            {
                return Text(result, "reason") is { } reason && Word().IsMatch(reason) ? new ParserReply.Rejected(reason) : throw Malformed();
            }

            if (Text(result, "status") != "parsed" || Text(result, "decoder") is not { Length: <= 100 } || recordings.GetArrayLength() != 1)
            {
                throw Malformed();
            }

            var one = recordings[0];
            var clock = one.GetProperty("clock");
            var start = clock.GetProperty("t0_utc_ms");
            var channels = one.TryGetProperty("channel_catalogue", out var catalogue)
                ? catalogue.EnumerateArray().ToArray() : [];
            var row = new ParsedRecording(
                Text(one, "fingerprint") ?? "",
                Text(one, "device_serial"),
                start.ValueKind == JsonValueKind.Null ? null : start.GetInt64(),
                Text(clock, "source") ?? "",
                one.GetProperty("duration_ms").GetInt64(),
                one.GetProperty("count").GetInt64(),
                new DeclaredDetails(Typed("driver"), Typed("vehicle"), Typed("venue"), Typed("series"), Typed("session"), Typed("comment")),
                channels.Select(c => Text(c, "name") ?? throw Malformed()).ToArray(),
                channels.Select(c => Text(c, "units") ?? "").ToArray()
            );
            // The start is between 2000 and 2100, or the logger's clock was never placed.
            if (channels.Length > 10000 || channels.Any(c => Text(c, "name") is not { Length: > 0 and <= 1024 }
                || Text(c, "units")?.Length > 200)) throw Malformed();
            if (!Digest().IsMatch(row.Fingerprint) || row.DeviceSerial?.Length > 100 || row.ClockSource is not ("gps" or "logger_local")
                || row.T0UtcMs is < 946_684_800_000 or > 4_102_444_800_000 || row.DurationMs < 0 || row.Samples <= 0)
            {
                throw Malformed();
            }

            return new ParserReply.Parsed(row);

            // PostgreSQL keeps no NUL in a text.
            string? Typed(string name) =>
                Text(one.GetProperty("declared"), name)?.Replace("\0", "", StringComparison.Ordinal).Trim() is { Length: > 0 } said
                    ? said[..Math.Min(said.Length, 1000)] : null;
        }
        catch (Exception wrong) when (wrong is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw Malformed();
        }
    }

    private static AttemptFailed Malformed() => new("The parser's reply is not of its form, or not whole.");

    private static string? Text(JsonElement of, string name) => of.GetProperty(name).GetString();

    [GeneratedRegex("^[a-z_]{1,40}$")]
    private static partial Regex Word();

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Digest();
}
