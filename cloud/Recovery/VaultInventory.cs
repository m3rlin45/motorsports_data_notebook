using System.Text.Json;

namespace InfernoCloud.Recovery;

public sealed record VaultObject(string Path, string Generation, string Sha256);
public sealed record VaultExport(
    int Version, string Bucket, string Point, DateTimeOffset PointAt, DateTimeOffset FencedAt,
    DateTimeOffset ListedAt, VaultObject[] Objects
);

/// <summary>Take a complete, generation-pinned inventory directly from the independent bucket.</summary>
public static class VaultInventory
{
    public static async Task<VaultExport> DownloadAsync(HttpClient client, string bucket, string point,
        DateTimeOffset pointAt, DateTimeOffset fencedAt, string directory, CancellationToken cancel)
    {
        if (Directory.Exists(directory) || File.Exists(directory))
            throw new RecoveryRefused("Use a new directory for the independent vault export.");
        Validate(new VaultExport(1, bucket, point, pointAt, fencedAt, DateTimeOffset.UtcNow, []));
        var before = await ListAsync(client, bucket, cancel);
        Directory.CreateDirectory(directory);
        var objects = new List<VaultObject>();
        foreach (var (name, generation) in before.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            LedgerEvidence.ParseName(name);
            var uri = BucketUri(bucket) + "/o/" + Uri.EscapeDataString(name) + "?alt=media&generation=" + generation;
            using var response = await client.GetAsync(uri, cancel);
            if (!response.IsSuccessStatusCode)
                throw new RecoveryRefused("An independently listed vault object could not be read at its recorded generation.");
            var bytes = await response.Content.ReadAsByteArrayAsync(cancel);
            var parts = name.Split('/');
            var parent = Path.Combine(directory, parts[1]);
            Directory.CreateDirectory(parent);
            await File.WriteAllBytesAsync(Path.Combine(parent, parts[2]), bytes, cancel);
            objects.Add(new VaultObject(name, generation, LedgerEvidence.Hash(bytes)));
        }
        var after = await ListAsync(client, bucket, cancel);
        if (before.Count != after.Count || before.Any(item => !after.TryGetValue(item.Key, out var generation) || generation != item.Value))
            throw new RecoveryRefused("The independent vault inventory changed while exporting. Confirm the source fence and retry.");
        return new VaultExport(1, bucket, point, pointAt, fencedAt, DateTimeOffset.UtcNow, [.. objects]);
    }

    private static string BucketUri(string bucket) => "https://storage.googleapis.com/storage/v1/b/" + Uri.EscapeDataString(bucket);

    private static async Task<Dictionary<string, string>> ListAsync(HttpClient client, string bucket, CancellationToken cancel)
    {
        var inventory = new Dictionary<string, string>(StringComparer.Ordinal);
        var pages = new HashSet<string>(StringComparer.Ordinal);
        string? token = null;
        do
        {
            var uri = BucketUri(bucket) + "/o?prefix=security%2F&fields=items(name,generation),nextPageToken";
            if (token is not null)
                uri += "&pageToken=" + Uri.EscapeDataString(token);
            using var response = await client.GetAsync(uri, cancel);
            if (!response.IsSuccessStatusCode)
                throw new RecoveryRefused("The independent vault listing failed.");
            using var page = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancel));
            if (page.RootElement.TryGetProperty("items", out var items))
            {
                foreach (var item in items.EnumerateArray())
                {
                    var name = item.GetProperty("name").GetString();
                    var generation = item.GetProperty("generation").GetString();
                    if (name is null || !IsGeneration(generation) || !inventory.TryAdd(name, generation!))
                        throw new RecoveryRefused("The independent vault listing contains a duplicate or invalid object.");
                    LedgerEvidence.ParseName(name);
                }
            }
            token = page.RootElement.TryGetProperty("nextPageToken", out var next) ? next.GetString() : null;
            if (token is not null && (token.Length == 0 || !pages.Add(token)))
                throw new RecoveryRefused("The independent vault listing has an invalid continuation token.");
        } while (token is not null);
        return inventory;
    }

    private static bool IsGeneration(string? generation) => generation is { Length: > 0 } && generation.All(char.IsAsciiDigit) && generation.Any(c => c != '0');

    public static void Validate(VaultExport manifest)
    {
        if (manifest is null || manifest.Version != 1 || manifest.Bucket is not { Length: >= 3 and <= 63 }
            || !manifest.Bucket.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_' or '.')
            || string.IsNullOrWhiteSpace(manifest.Point) || manifest.PointAt == default || manifest.FencedAt < manifest.PointAt
            || manifest.ListedAt < manifest.FencedAt || manifest.ListedAt > DateTimeOffset.UtcNow || manifest.Objects is null)
            throw new RecoveryRefused("The vault inventory is missing, invalid or predates the selected recovery point or fence.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in manifest.Objects)
        {
            if (item is null || !IsGeneration(item.Generation) || item.Sha256 is not { Length: 64 }
                || !item.Sha256.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')) || !seen.Add(item.Path))
                throw new RecoveryRefused("The vault inventory contains an invalid or duplicate object.");
            LedgerEvidence.ParseName(item.Path);
        }
    }

    public static VaultExport Read(string path) => JsonSerializer.Deserialize<VaultExport>(File.ReadAllBytes(path), LedgerEvidence.Json)
        ?? throw new RecoveryRefused("The independent vault inventory is missing or empty.");

    public static void Write(string path, VaultExport manifest)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(file, manifest, LedgerEvidence.Json);
    }
}
