using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InfernoCloud.Recovery;

public sealed record SecurityEvent(
    int Version, Guid Id, DateTimeOffset At, string Kind, Guid? AccountId, Guid? TeamId,
    Guid? TargetId, string? Role, string? PriorRole, string? State
);

public sealed record SecurityOperation(int Version, Guid OperationId, SecurityEvent[] Events);
public sealed record OperationEvidence(SecurityOperation Operation, bool Confirmed);

// The independent administrator records the frozen source's complete inventory either at
// protection cutover or at final source fencing. A cutover seal alone cannot prove a fresh
// vault export, and a final source seal is valid only for its selected recovery point.
public sealed record CoverageSeal(
    int Version, string Mode, string Point, string Bucket, DateTimeOffset InstalledAt,
    DateTimeOffset SealedAt, string InventoryHash, SecurityOperation[] Operations, SecurityOperation[] Aborted
);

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

    public static IReadOnlyDictionary<Guid, OperationEvidence> ReadObjects(string directory, VaultExport manifest)
    {
        VaultInventory.Validate(manifest);
        if (!Directory.Exists(directory))
            throw new RecoveryRefused("The independently exported security ledger directory is missing.");

        var expected = manifest.Objects.ToDictionary(item => item.Path, StringComparer.Ordinal);
        var attempts = new List<(SecurityOperation Operation, bool Confirmed)>();
        foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            var name = "security/" + Path.GetRelativePath(directory, path).Replace(Path.DirectorySeparatorChar, '/');
            var (id, confirmed) = ParseName(name);
            var bytes = File.ReadAllBytes(path);
            if (!expected.Remove(name, out var item) || Hash(bytes) != item.Sha256)
                throw new RecoveryRefused("The downloaded objects differ from the independent vault inventory.");
            var operation = JsonSerializer.Deserialize<SecurityOperation>(bytes, Json)
                ?? throw new RecoveryRefused("A ledger operation object is empty.");
            if (operation.OperationId != id)
                throw new RecoveryRefused("A ledger operation ID differs from its object name.");
            attempts.Add((operation, confirmed));
        }
        if (expected.Count != 0)
            throw new RecoveryRefused("An object listed by the independent vault is missing from the download.");
        return Match(attempts);
    }

    internal static (Guid Id, bool Confirmed) ParseName(string name)
    {
        if (string.IsNullOrEmpty(name))
            throw new RecoveryRefused("The vault security prefix contains an empty object name.");
        var parts = name.Split('/');
        if (parts.Length != 3 || parts[0] != "security" || !Guid.TryParseExact(parts[1], "D", out var id) || id == Guid.Empty
            || !parts[2].EndsWith(".json", StringComparison.Ordinal))
            throw new RecoveryRefused("The vault security prefix contains an unexpected object name.");
        var file = parts[2][..^5];
        var confirmed = file.StartsWith("committed-", StringComparison.Ordinal);
        var prefix = confirmed ? "committed-" : "intent-";
        if (!file.StartsWith(prefix, StringComparison.Ordinal) || !Guid.TryParseExact(file[prefix.Length..], "D", out var attempt) || attempt == Guid.Empty
            || parts[1] != id.ToString("D") || file != prefix + attempt.ToString("D"))
            throw new RecoveryRefused("The vault security prefix contains an unexpected object name.");
        return (id, confirmed);
    }

    public static IReadOnlyDictionary<Guid, OperationEvidence> Match(IEnumerable<(SecurityOperation Operation, bool Confirmed)> attempts)
    {
        var intents = Inventory(attempts.Where(attempt => !attempt.Confirmed).Select(attempt => attempt.Operation));
        var confirmations = Inventory(attempts.Where(attempt => attempt.Confirmed).Select(attempt => attempt.Operation));
        foreach (var (id, confirmation) in confirmations)
        {
            if (!intents.TryGetValue(id, out var intent) || !Same(intent, confirmation))
                throw new RecoveryRefused("A confirmation has no identical complete intent.");
        }
        return intents.ToDictionary(item => item.Key, item => new OperationEvidence(item.Value, confirmations.ContainsKey(item.Key)));
    }

    public static IReadOnlyDictionary<Guid, SecurityOperation> Inventory(IEnumerable<SecurityOperation> operations)
    {
        var inventory = new Dictionary<Guid, SecurityOperation>();
        var owners = new Dictionary<Guid, Guid>();
        foreach (var operation in operations)
        {
            if (operation is null || operation.Version != 2 || operation.OperationId == Guid.Empty || operation.Events is not { Length: > 0 })
                throw new RecoveryRefused("The ledger contains an invalid or empty operation.");
            var ids = new HashSet<Guid>();
            foreach (var entry in operation.Events)
            {
                Validate(entry);
                if (!ids.Add(entry.Id))
                    throw new RecoveryRefused("An operation contains a duplicate event ID.");
                if (!owners.TryAdd(entry.Id, operation.OperationId) && owners[entry.Id] != operation.OperationId)
                    throw new RecoveryRefused("An event belongs to multiple operations.");
            }
            if (!inventory.TryAdd(operation.OperationId, operation) && !Same(inventory[operation.OperationId], operation))
                throw new RecoveryRefused("The ledger contains conflicting attempts for the same operation.");
        }
        return inventory;
    }

    internal static bool Same(SecurityOperation first, SecurityOperation second) =>
        first.Version == second.Version && first.OperationId == second.OperationId
        && first.Events.OrderBy(entry => entry.Id).SequenceEqual(second.Events.OrderBy(entry => entry.Id));

    // A source inventory can prove commitment of an intent after PostgreSQL has settled.
    // An intent without a matching source commit is an aborted or interrupted attempt.
    // A confirmation without its source rows is inconsistent with a final authoritative source.
    internal static void RequireSource(
        IReadOnlyDictionary<Guid, SecurityOperation> source,
        IReadOnlyDictionary<Guid, OperationEvidence> evidence, DateTimeOffset at, bool cutover)
    {
        foreach (var (id, copy) in evidence)
        {
            if (source.TryGetValue(id, out var committed))
            {
                if (!Same(committed, copy.Operation) || (cutover && !copy.Confirmed))
                    throw new RecoveryRefused("The vault operation differs from the frozen source, or cutover confirmations are incomplete.");
            }
            else if (copy.Confirmed)
                throw new RecoveryRefused("A confirmed vault operation is absent from the authoritative frozen source.");
        }
        var floor = at.AddDays(-365);
        if (source.Values.Any(operation => !evidence.ContainsKey(operation.OperationId) &&
            (cutover || operation.Events.Any(entry => entry.At > floor))))
            throw new RecoveryRefused("The independent ledger is missing a required source operation.");
        // Also reject event IDs that are reused between otherwise distinct source/vault operations.
        Inventory(source.Values.Concat(evidence.Values.Select(copy => copy.Operation)));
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

    internal static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    internal static string ManifestHash(VaultExport manifest) => Hash(JsonSerializer.SerializeToUtf8Bytes(manifest, Json));

    public static CoverageSeal ReadSeal(string path) => JsonSerializer.Deserialize<CoverageSeal>(File.ReadAllBytes(path), Json)
        ?? throw new RecoveryRefused("The coverage seal is missing or empty.");

    public static void WriteSeal(string path, CoverageSeal seal)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(file, seal, Json);
    }
}
