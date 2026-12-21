using System.Text.Json;
using System.Text.Json.Serialization;

namespace InfernoCloud.Recovery;

public sealed record SecurityEvent(
    int Version,
    Guid Id,
    DateTimeOffset At,
    string Kind,
    Guid? AccountId,
    Guid? TeamId,
    Guid? TargetId,
    string? Role,
    string? PriorRole,
    string? State
);

/// <summary>
/// A frozen source inventory bound to the recovery point chosen by the vault administrator.
/// The administrator must keep the source fenced after making it. A historical inventory
/// or an inventory of the copied objects alone cannot establish end-of-source coverage.
/// </summary>
public sealed record CoverageSeal(int Version, string Backup, DateTimeOffset InstalledAt, DateTimeOffset SealedAt, SecurityEvent[] Events);

public sealed class RecoveryRefused(string message) : Exception(message);

public static class LedgerEvidence
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
    };

    public static IReadOnlyDictionary<Guid, SecurityEvent> ReadObjects(string directory)
    {
        if (!Directory.Exists(directory))
            throw new RecoveryRefused("The independently exported security ledger directory is missing.");

        var events = new List<SecurityEvent>();
        foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            var parts = Path.GetRelativePath(directory, path).Split(Path.DirectorySeparatorChar);
            if (parts.Length != 2 || !Guid.TryParseExact(parts[0], "D", out var id)
                || Path.GetExtension(parts[1]) != ".json" || !Guid.TryParseExact(Path.GetFileNameWithoutExtension(parts[1]), "D", out _))
                throw new RecoveryRefused("The exported security ledger contains an unexpected object name.");

            var entry = JsonSerializer.Deserialize<SecurityEvent>(File.ReadAllBytes(path), Json)
                ?? throw new RecoveryRefused("A ledger object is empty.");
            if (entry.Id != id)
                throw new RecoveryRefused("A ledger object's ID differs from its object name.");
            events.Add(entry);
        }
        return Inventory(events);
    }

    public static IReadOnlyDictionary<Guid, SecurityEvent> Inventory(IEnumerable<SecurityEvent> events)
    {
        var inventory = new Dictionary<Guid, SecurityEvent>();
        foreach (var entry in events)
        {
            Validate(entry);
            if (!inventory.TryAdd(entry.Id, entry) && inventory[entry.Id] != entry)
                throw new RecoveryRefused("The ledger contains conflicting events under the same ID.");
        }
        return inventory;
    }

    internal static void RequireCopies(
        IReadOnlyDictionary<Guid, SecurityEvent> expected, IReadOnlyDictionary<Guid, SecurityEvent> copied, DateTimeOffset sealedAt)
    {
        // The bucket's retention ages out objects after 365 days. Only entries already
        // that old at the seal can legitimately be absent. Restore separately requires
        // any such missing copy to have been present in the actual database snapshot.
        var floor = sealedAt.AddDays(-365);
        if (copied.Any(item => !expected.TryGetValue(item.Key, out var entry) || entry != item.Value)
            || expected.Values.Any(entry => entry.At > floor && !copied.ContainsKey(entry.Id)))
            throw new RecoveryRefused("The independent ledger differs from the frozen source inventory. Coverage is incomplete or unknown.");
    }

    private static void Validate(SecurityEvent entry)
    {
        static bool Id(Guid? id) => id is { } value && value != Guid.Empty;
        static bool Role(string? role) => role is "owner" or "admin" or "engineer" or "driver" or "viewer";

        if (entry is null || entry.Version != 1 || !Id(entry.Id) || entry.At == default)
            throw new RecoveryRefused("A ledger event has an unsupported version or invalid identity or time.");

        var valid = entry.Kind switch
        {
            "account-deleted" or "account-created" or "address-changed" => Id(entry.AccountId),
            "credential-deleted" or "credential-created" => Id(entry.AccountId) && Id(entry.TargetId),
            "membership-created" => Id(entry.AccountId) && Id(entry.TeamId) && Id(entry.TargetId) && Role(entry.Role),
            "membership-deleted" => Id(entry.AccountId) && Id(entry.TeamId) && Id(entry.TargetId) && Role(entry.PriorRole),
            "membership-changed" => Id(entry.AccountId) && Id(entry.TeamId) && Id(entry.TargetId) && Role(entry.Role) && Role(entry.PriorRole),
            "team-changed" => Id(entry.TeamId) && !string.IsNullOrEmpty(entry.State),
            "support-person-created" or "support-person-removed" => Id(entry.AccountId) && Id(entry.TargetId),
            "invitation-created" or "invitation-revoked" => Id(entry.TeamId) && Id(entry.TargetId),
            "operator-action-ended" => Id(entry.TargetId) && entry.State == "ended",
            _ => false,
        };
        if (!valid)
            throw new RecoveryRefused("The ledger contains an unsupported or malformed event.");
    }

    public static CoverageSeal ReadSeal(string path) => JsonSerializer.Deserialize<CoverageSeal>(File.ReadAllBytes(path), Json)
        ?? throw new RecoveryRefused("The coverage seal is missing or empty.");

    public static void WriteSeal(string path, CoverageSeal seal)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(file, seal, Json);
    }
}
