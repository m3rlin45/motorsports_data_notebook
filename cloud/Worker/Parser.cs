using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.Worker;

public abstract record ParserReply
{
    public sealed record Rejected(string Reason) : ParserReply;

    /// <summary>One recording: the row the database keeps, and as Parquet what else the file told of it and its samples.</summary>
    public sealed record Parsed(ParsedRecording Row, string Decoder, ReadOnlyMemory<byte> Facts, ReadOnlyMemory<byte> Samples, ReadOnlyMemory<byte> Structure) : ParserReply;
}

/// <summary>
/// Asks the parser for one file (src/motorsports_data_notebook/cloud_etl/serve.py). It read bytes nobody
/// vouches for, so its reply is held to its form before any of it is used.
/// </summary>
public sealed partial class Parser(HttpClient http, IGoogleIdentity identity, string address)
{
    // The largest of 435 real logs is under half of this. The reply is held in memory.
    public const int MaxReply = 128 << 20;
    private const int MaxDocument = 4 << 20;

    public async Task<ParserReply> ParseAsync(string link, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, address)
        {
            Content = GoogleApi.Json(new JsonObject { ["url"] = link, ["structure"] = 2 }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await identity.IdentityTokenAsync(address, cancel));
        using var reply = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        if (!reply.IsSuccessStatusCode)
        {
            throw new AttemptFailed($"The parser answered {(int)reply.StatusCode}.");
        }

        using var held = new MemoryStream();
        await using var body = await reply.Content.ReadAsStreamAsync(cancel);
        var block = new byte[1 << 16];
        int read;
        while ((read = await body.ReadAsync(block, cancel)) > 0)
        {
            if (held.Length + read > MaxReply)
            {
                return new ParserReply.Rejected("too_large");
            }

            held.Write(block, 0, read);
        }

        return Read(held.GetBuffer().AsMemory(0, (int)held.Length));
    }

    public static ParserReply Read(ReadOnlyMemory<byte> reply)
    {
        var line = reply.Span.IndexOf((byte)'\n');
        if (line is < 0 or > MaxDocument)
        {
            throw Malformed();
        }

        try
        {
            using var document = JsonDocument.Parse(reply[..line]);
            var result = document.RootElement;
            var recordings = result.GetProperty("recordings");
            if (Text(result, "status") == "rejected")
            {
                return Text(result, "reason") is { } reason && Word().IsMatch(reason) ? new ParserReply.Rejected(reason) : throw Malformed();
            }

            if (Text(result, "status") != "parsed" || Text(result, "decoder") is not { Length: <= 100 } decoder || recordings.GetArrayLength() != 1)
            {
                throw Malformed();
            }

            var one = recordings[0];
            var clock = one.GetProperty("clock");
            var start = clock.GetProperty("t0_utc_ms");
            var channels = one.TryGetProperty("channel_catalogue", out var catalogue)
                ? catalogue.EnumerateArray().ToArray() : [];
            var periods = one.TryGetProperty("periods", out var detected)
                ? detected.EnumerateArray().Select(p => new RecordedPeriod(p.GetProperty("start_ms").GetInt64(),
                    p.GetProperty("limit_ms").GetInt64(), p.GetProperty("proof").GetInt32())).ToArray() : [];
            var row = new ParsedRecording(
                Text(one, "fingerprint") ?? "",
                Text(one, "device_serial"),
                start.ValueKind == JsonValueKind.Null ? null : start.GetInt64(),
                Text(clock, "source") ?? "",
                one.GetProperty("duration_ms").GetInt64(),
                one.GetProperty("count").GetInt64(),
                new DeclaredDetails(Typed("driver"), Typed("vehicle"), Typed("venue"), Typed("series"), Typed("session"), Typed("comment")),
                channels.Select(c => Text(c, "name") ?? throw Malformed()).ToArray(),
                channels.Select(c => Text(c, "units") ?? "").ToArray(), periods
            );
            // The start is between 2000 and 2100, or the logger's clock was never placed.
            long last = 0;
            if (periods.Length > 256) throw Malformed();
            foreach (var period in periods)
            {
                if (period.StartMs < last || period.LimitMs <= period.StartMs || period.LimitMs - 1 > row.DurationMs
                    || period.LimitMs > 315576000000 || period.Proof is < 0 or > 15) throw Malformed();
                last = period.LimitMs;
            }
            if (channels.Length > 10000 || channels.Any(c => Text(c, "name") is not { Length: > 0 and <= 1024 }
                || Text(c, "units")?.Length > 200)) throw Malformed();
            if (!Digest().IsMatch(row.Fingerprint) || row.DeviceSerial?.Length > 100 || row.ClockSource is not ("gps" or "logger_local")
                || row.T0UtcMs is < 946_684_800_000 or > 4_102_444_800_000 || row.DurationMs < 0 || row.Samples <= 0
                || one.GetProperty("files").GetArrayLength() != 3)
            {
                throw Malformed();
            }

            var rest = reply[(line + 1)..];
            var (facts, samples, structure) = (Next(0), Next(1), Next(2));
            return rest.IsEmpty ? new ParserReply.Parsed(row, decoder, facts, samples, structure) : throw Malformed();

            ReadOnlyMemory<byte> Next(int number)
            {
                var said = one.GetProperty("files")[number];
                var length = said.GetProperty("bytes").GetInt32();
                if (length < 0 || length > rest.Length || Text(said, "sha256") != Convert.ToHexStringLower(SHA256.HashData(rest.Span[..length])))
                {
                    throw Malformed();
                }

                var file = rest[..length];
                rest = rest[length..];
                return file;
            }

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
