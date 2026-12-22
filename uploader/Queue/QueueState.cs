using System.Text.Json.Serialization;

namespace Inferno.Uploader;

internal enum FilePhase { Pending, Excluded, Stored, Rejected }

internal readonly record struct FileStamp(
    [property: JsonRequired] long Length,
    [property: JsonRequired] long ModifiedTicks,
    [property: JsonRequired] long CreatedTicks);

internal sealed class FileEntry
{
    [JsonRequired]
    public FileStamp Stamp { get; set; }
    [JsonRequired]
    public long ObservedMs { get; set; }
    [JsonRequired]
    public FilePhase Phase { get; set; }
    [JsonRequired]
    public bool Unavailable { get; set; }
    [JsonRequired]
    public int Attempts { get; set; }
    [JsonRequired]
    public long RetryAtMs { get; set; }
    [JsonRequired]
    public bool QuotaBlocked { get; set; }
}

internal sealed class QueueState
{
    [JsonRequired]
    public int Version { get; set; } = 2;
    [JsonRequired]
    public Guid Team { get; set; }
    [JsonRequired]
    public string Folder { get; set; } = "";
    [JsonRequired]
    public bool Revoked { get; set; }
    [JsonRequired]
    public Dictionary<string, FileEntry> Files { get; set; } = new();
    [JsonRequired]
    public HashSet<string> StoredHashes { get; set; } = new(StringComparer.Ordinal);
    [JsonRequired]
    public HashSet<string> ExcludedHashes { get; set; } = new(StringComparer.Ordinal);
}

[JsonSerializable(typeof(QueueState))]
internal partial class QueueJsonContext : JsonSerializerContext;
