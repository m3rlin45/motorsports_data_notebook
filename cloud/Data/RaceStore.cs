using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InfernoCloud.Data;

public sealed record RaceWrite(Guid TeamId, Guid PersonId, Guid MembershipId, Guid OperationId,
    string Kind, Guid Id, JsonElement Data, long? ExpectedVersion = null, DateTime? ClientAt = null, long? ClientClockOffsetMs = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AlertEndpoint = null);

public partial record RaceSnapshot
{
    public required Guid TeamId { get; init; }
    public required string TeamName { get; init; }
    public required Guid PersonId { get; init; }
    public required Guid MembershipId { get; init; }
    public required string Role { get; init; }
    public bool Scoped { get; init; }
    public bool Admin => Role is "owner" or "admin";
    public bool CanEdit => Admin || Role == "engineer";
    public bool CanPlan => CanEdit && !Scoped;
    public long DataVersion { get; init; }
    public IReadOnlyList<Car> Cars { get; init; } = [];
    public IReadOnlyList<RacePerson> People { get; init; } = [];
    public IReadOnlyList<RaceEvent> Events { get; init; } = [];
    public IReadOnlyList<RaceSession> Sessions { get; init; } = [];
    public IReadOnlyList<Stint> Stints { get; set; } = [];
    public IReadOnlyList<RaceMember> Members { get; init; } = [];
    public IReadOnlyList<RaceScope> Scopes { get; init; } = [];

    public bool Allows(Guid? car, Guid race) => !Scoped || Scopes.Any(rule =>
        (rule.ExpiresAt == null || rule.ExpiresAt > DateTime.UtcNow)
        && (rule.CarId == null || rule.CarId == car)
        && (rule.EventId == null || rule.EventId == race));
}

// The team anchor serializes the authorization snapshot, expected-version checks,
// edit, data version and receipt. No client-supplied team goes to a statement.
public partial class RaceStore(TeamRequest db)
{
    private static readonly JsonSerializerOptions Input = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
    };

    private static T Parse<T>(JsonElement data) where T : class =>
        data.Deserialize<T>(Input) ?? throw new ArgumentException("Missing data.");

    public Task<RaceSnapshot?> ReadAsync() => ReadAsync(false);

    private async Task<RaceSnapshot?> ReadAsync(bool forTelemetry)
    {
        await db.ReadOneAsync(TeamSql.LockUploads, None.Value);
        var members = await db.ReadAsync(RaceSql.Members, None.Value);
        var member = members.SingleOrDefault(m => m.PersonId == db.Person);
        if (member == null || member.Role != db.Role || member.Scoped != db.Scoped) return null;

        var version = (await db.ReadOneAsync(RaceSql.Version, None.Value)).DataVersion;
        var purged = (await db.ReadAsync(RaceSql.Purged, None.Value)).Select(row => row.Id).ToHashSet();
        var people = (await db.ReadAsync(RaceSql.People, None.Value)).Where(p => !purged.Contains(p.Id)).ToArray();
        var names = people.ToDictionary(p => p.Id, p => p.Name);
        var identity = new RaceSnapshot
        {
            TeamId = db.Team,
            TeamName = db.TeamName,
            PersonId = db.Person,
            Role = member.Role,
            MembershipId = member.Id,
            Scoped = member.Scoped,
        };
        var scopes = await db.ReadAsync(RaceSql.Scopes, None.Value);
        var cars = await db.ReadAsync(RaceSql.Cars, None.Value);
        var events = await db.ReadAsync(RaceSql.Events, None.Value);
        var sessions = await db.ReadAsync(RaceSql.Sessions, None.Value);
        var stints = await db.ReadAsync(RaceSql.Stints, None.Value);
        var liveCars = cars.Where(c => c.DeletedAt == null).Select(c => c.Id).ToHashSet();
        var livePeople = people.Where(p => p.DeletedAt == null).Select(p => p.Id).ToHashSet();
        var liveEvents = events.Where(e => e.DeletedAt == null).Select(e => e.Id).ToHashSet();
        var parents = sessions.Where(s => s.DeletedAt == null && liveEvents.Contains(s.EventId)).ToDictionary(s => s.Id, s => s.EventId);
        var access = identity with
        {
            DataVersion = db.Scoped ? 0 : version,
            Members = identity.Admin ? members.Select(m => m with { Name = names[m.PersonId], RowVersion = version + 1 }).ToArray() : [],
            Scopes = scopes.Where(r => identity.Admin || (db.Scoped && r.MemberId == member.Id && (r.ExpiresAt == null || r.ExpiresAt > DateTime.UtcNow)
                && (r.CarId == null || liveCars.Contains(r.CarId.Value)) && (r.EventId == null || liveEvents.Contains(r.EventId.Value)))).ToArray(),
        };
        // Drop hidden parents before traversing assignments. A marked car or
        // person leaves the historic run, but contributes no visible identity.
        var runs = stints.Where(s => parents.TryGetValue(s.SessionId, out var race) &&
                (!db.Scoped || (s.DeletedAt == null && access.Allows(s.CarId, race) && (s.CarId == null || liveCars.Contains(s.CarId.Value)))))
            .Select(s => s with
            {
                CarId = liveCars.Contains(s.CarId.GetValueOrDefault()) ? s.CarId : null,
                DriverId = livePeople.Contains(s.DriverId.GetValueOrDefault()) ? s.DriverId : null,
            }).ToArray();
        var sessionIds = runs.Select(s => s.SessionId).ToHashSet();
        var eventIds = sessionIds.Select(id => parents[id]).ToHashSet();
        var carIds = runs.Select(s => s.CarId).ToHashSet();
        var drivers = runs.Select(s => s.DriverId).ToHashSet();
        var state = access with
        {
            Cars = cars.Where(c => !db.Scoped || carIds.Contains(c.Id)).ToArray(),
            Events = events.Where(e => !db.Scoped || eventIds.Contains(e.Id)).ToArray(),
            Sessions = sessions.Where(s => liveEvents.Contains(s.EventId) && (!db.Scoped || sessionIds.Contains(s.Id))).ToArray(),
            Stints = runs,
            People = people.Where(p => !db.Scoped || drivers.Contains(p.Id) || p.Id == db.Person).ToArray(),
        };
        await LoadSetupAsync(state);
        if (state.CanPlan || forTelemetry) await LoadReviewAsync(state, forTelemetry);
        return state;
    }

    public string Entered { get; private set; } = "[]";

    public async Task<string> WriteAsync(RaceWrite write)
    {
        if (write.TeamId != db.Team || write.PersonId != db.Person || write.Id == Guid.Empty || write.OperationId == Guid.Empty)
            return "denied";
        var state = await ReadAsync();
        if (state == null || state.MembershipId != write.MembershipId) return "denied";
        if (write.ClientClockOffsetMs is < -315576000000 or > 315576000000 || write.Data.ValueKind != JsonValueKind.Object || string.IsNullOrWhiteSpace(write.Kind) || write.Kind.Length > 64 ||
            write.ClientAt is { Kind: not DateTimeKind.Utc } || write.ExpectedVersion is < 0 or long.MaxValue) return "invalid";
        var key = new RaceId(write.OperationId);
        // The receipt authorizes an acknowledgement only for the same role and
        // live access rules. Expiry or replacement cannot reveal the old result.
        var digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            write,
            state.Role,
            state.Scoped,
            Rules = state.Scoped ? state.Scopes.OrderBy(r => r.CarId).ThenBy(r => r.EventId).ThenBy(r => r.ExpiresAt).ToArray() : [],
        })));
        var receipt = await db.ReadOptionalAsync(RaceSql.Receipt, key);
        if (receipt != null)
        {
            return receipt.MembershipId == state.MembershipId && receipt.Digest == digest ? receipt.Status : "denied";
        }

        if (state.Scoped && write.Kind == "stint" && !state.Stints.Any(s => s.Id == write.Id)) return "denied";
        // A new operation id must not revive a purged subject or its children.
        if ((await db.ReadAsync(RaceSql.Purged, None.Value)).Any(row => row.Id == write.Id)) return "denied";

        var result = await ApplyAsync(state, write);
        if (result is not ("stored" or "conflict")) return result;
        if (result == "stored") await db.RunAsync(RaceSql.Advance, None.Value);
        var version = await db.ReadOneAsync(RaceSql.Version, None.Value);
        await db.RunAsync(RaceSql.Record, new RaceReceipt(write.OperationId, state.MembershipId, db.Person, write.Id,
            write.Kind, digest, result, write.ClientAt, write.ClientClockOffsetMs, version.DataVersion));
        // The receipt and the copy stamp are committed together. An exact
        // receipt replay and a rejected save send nothing.
        if (result == "stored" && write.Kind is not ("note" or "scope"))
            Entered = await db.EnteredAsync(write.Kind);
        return result;
    }

}
