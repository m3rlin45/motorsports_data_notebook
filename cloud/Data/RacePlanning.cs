using System.Globalization;
using System.Text.Json;
namespace InfernoCloud.Data;

public partial class RaceStore
{
    private sealed record Mark(string Type);
    private sealed record ScopeInput(Guid? CarId, Guid? EventId, DateTime? ExpiresAt);
    private sealed record ScopeChange(bool Scoped, ScopeInput[] Scopes);

    private static bool Date(string? date) =>
        DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static bool Window(DateTime? start, DateTime? end) =>
        start is null or { Kind: DateTimeKind.Utc } && end is null or { Kind: DateTimeKind.Utc }
        && (end == null || start < end);

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private async Task<string> ChangeAsync<T>(Statement<T, None> insert, Statement<T, None> update, T row, long version)
        where T : class => await db.RunAsync(version == 1 ? insert : update, row) == 1 ? "stored" : "conflict";

    private async Task<string> ApplyAsync(RaceSnapshot state, RaceWrite w)
    {
        if (w.Kind.StartsWith("review.", StringComparison.Ordinal)) return await ReviewAsync(state, w);
        var lifecycle = w.Kind is "delete" or "restore" or "purge";
        var type = lifecycle ? Parse<Mark>(w.Data).Type : w.Kind;
        var id = w.Id;
        var expected = w.ExpectedVersion ?? 0;
        var version = expected + 1;
        if (type == "scope" && !lifecycle) return await ScopesAsync(state, w);
        if (type is not ("car" or "retire" or "reactivate" or "person" or "event" or "session" or "stint"))
            return w.Kind == "purge" && type != "note" ? "invalid" : await ApplySetupAsync(state, w);

        if ((lifecycle && type is "retire" or "reactivate") || !state.CanEdit || (state.Scoped && type != "stint") || ((lifecycle || type is "retire" or "reactivate") && !state.Admin))
            return "denied";
        DateTime? mark = w.Kind switch { "delete" => DateTime.UtcNow, "purge" => DateTime.UtcNow.AddDays(-14), _ => null };
        bool Current(long? actual, DateTime? marked) =>
            expected == (actual ?? 0) && (!lifecycle || actual.HasValue) &&
            (w.Kind is "restore" or "purge" ? marked > DateTime.UtcNow.AddDays(-14) : marked == null);
        switch (type)
        {
            case "car" or "retire" or "reactivate":
                {
                    var old = state.Cars.SingleOrDefault(c => c.Id == id);
                    if (!Current(old?.RowVersion, old?.DeletedAt)) return "conflict";
                    if (lifecycle || type != "car")
                    {
                        if (old == null || (type == "retire" && old.RetiredAt != null) || (type == "reactivate" && old.RetiredAt == null)) return "conflict";
                        return await ChangeAsync(RaceSql.InsertCar, RaceSql.UpdateCar, old with
                        {
                            DeletedAt = mark,
                            RowVersion = version,
                            RetiredAt = lifecycle ? old.RetiredAt : type == "retire" ? DateTime.UtcNow : null
                        }, version);
                    }
                    var c = Parse<Car>(w.Data);
                    if (string.IsNullOrWhiteSpace(c.Name)) return "invalid";
                    var car = new Car(id, c.Name.Trim(), Blank(c.Manufacturer), Blank(c.Model), c.ModelYear, Blank(c.ChassisNumber), old?.RetiredAt, null, version);
                    return await ChangeAsync(RaceSql.InsertCar, RaceSql.UpdateCar, car, version);
                }
            case "person":
                {
                    var old = state.People.SingleOrDefault(p => p.Id == id);
                    if (!Current(old?.RowVersion, old?.DeletedAt)) return "conflict";
                    if (old != null && (await db.ReadAsync(RaceSql.Members, None.Value)).Any(m => m.PersonId == id)) return "denied";
                    var name = lifecycle ? old!.Name : Parse<RacePerson>(w.Data).Name?.Trim();
                    if (string.IsNullOrWhiteSpace(name) || name.Length > 100 || name.StartsWith("Inferno Racing support", StringComparison.OrdinalIgnoreCase)) return "invalid";
                    return await ChangeAsync(RaceSql.InsertPerson, RaceSql.UpdatePerson, new RacePerson(id, name, mark, version), version);
                }
            case "event":
                {
                    var old = state.Events.SingleOrDefault(e => e.Id == id);
                    if (!Current(old?.RowVersion, old?.DeletedAt)) return "conflict";
                    var e = lifecycle ? old! : Parse<RaceEvent>(w.Data);
                    if (!lifecycle && (string.IsNullOrWhiteSpace(e.Name) || !Date(e.StartsOn) || !Date(e.EndsOn) ||
                        string.CompareOrdinal(e.StartsOn, e.EndsOn) > 0 || string.IsNullOrWhiteSpace(e.TimeZone) ||
                        !TimeZoneInfo.TryFindSystemTimeZoneById(e.TimeZone, out _) || e.Kind is not ("practice" or "race" or "test" or "other"))) return "invalid";
                    return await ChangeAsync(RaceSql.InsertEvent, RaceSql.UpdateEvent, e with { Id = id, Name = e.Name.Trim(), Venue = Blank(e.Venue), DeletedAt = mark, RowVersion = version }, version);
                }
            case "session":
                {
                    var old = state.Sessions.SingleOrDefault(s => s.Id == id);
                    if (!Current(old?.RowVersion, old?.DeletedAt)) return "conflict";
                    var s = lifecycle ? old! : Parse<RaceSession>(w.Data);
                    if (!state.Events.Any(e => e.Id == s.EventId && e.DeletedAt == null) || (old != null && old.EventId != s.EventId)) return "denied";
                    if (string.IsNullOrWhiteSpace(s.Name) || s.Kind is not ("practice" or "qualifying" or "race") ||
                        (s.VenueDay != null && !Date(s.VenueDay)) || !Window(s.PlannedStart, s.PlannedEnd) || !Window(s.ActualStart, s.ActualEnd)) return "invalid";
                    return await ChangeAsync(RaceSql.InsertSession, RaceSql.UpdateSession, s with
                    {
                        Id = id,
                        Name = s.Name.Trim(),
                        DeletedAt = mark,
                        RowVersion = version,
                        // Older clients omit both fields. An explicit null or blank clears one.
                        Plans = w.Data.TryGetProperty("plans", out _) ? Blank(s.Plans) : old?.Plans,
                        Goals = w.Data.TryGetProperty("goals", out _) ? Blank(s.Goals) : old?.Goals
                    }, version);
                }
            case "stint":
                {
                    var old = state.Stints.SingleOrDefault(s => s.Id == id);
                    if (state.Scoped && old == null) return "denied";
                    if (!Current(old?.RowVersion, old?.DeletedAt)) return "conflict";
                    var s = lifecycle ? old! : Parse<Stint>(w.Data);
                    var parent = state.Sessions.SingleOrDefault(x => x.Id == s.SessionId && x.DeletedAt == null);
                    if (parent == null || !state.Allows(s.CarId, parent.EventId) || (old != null && old.SessionId != s.SessionId)) return "denied";
                    if (!lifecycle)
                    {
                        if (s.CarId != null && !state.Cars.Any(c => c.Id == s.CarId && c.DeletedAt == null && (c.RetiredAt == null || old?.CarId == c.Id))) return "denied";
                        if (s.DriverId != null && !state.People.Any(p => p.Id == s.DriverId && p.DeletedAt == null)) return "denied";
                        if (!Window(s.PlannedStart, s.PlannedEnd) || !Window(s.PitOutAt, s.PitInAt)
                            || (s.State == "driven" ? s.CarId == null || s.PitOutAt == null : s.State is not ("planned" or "cancelled") || s.PitOutAt != null)
                            || (old?.State == "driven" && s.State != "driven")) return "invalid";
                    }
                    if (!lifecycle && old != null && old.CarId != s.CarId)
                    {
                        var reviews = (await db.ReadAsync(ReviewSql.ReadPitReview, None.Value)).GroupBy(r => r.PeriodId);
                        if (reviews.Any(g => g.MaxBy(r => r.Revision)?.StintId == id)) return "conflict";
                    }
                    var row = s with { Id = id, RowVersion = version, DeletedAt = mark };
                    var result = await ChangeAsync(RaceSql.InsertStint, RaceSql.UpdateStint, row, version);
                    if (result != "stored" || lifecycle) return result;
                    var assignment = await AssignAsync(state, row, w);
                    if (assignment != "stored") throw new RaceRefused(assignment);
                    return "stored";
                }
            default: return "invalid";
        }
    }

    private async Task<string> ScopesAsync(RaceSnapshot state, RaceWrite w)
    {
        var member = state.Members.FirstOrDefault(m => m.Id == w.Id);
        if (!state.Admin || member is not { Scoped: true }) return "denied";
        if (member.RowVersion != w.ExpectedVersion) return "conflict";
        var change = Parse<ScopeChange>(w.Data);
        if (change.Scopes == null || !change.Scoped) return "invalid";
        foreach (var rule in change.Scopes)
        {
            if (rule == null || (rule.CarId == null && rule.EventId == null) || rule.ExpiresAt is { Kind: not DateTimeKind.Utc }) return "invalid";
            if (rule.CarId != null && !state.Cars.Any(c => c.Id == rule.CarId && c.DeletedAt == null)) return "denied";
            if (rule.EventId != null && !state.Events.Any(e => e.Id == rule.EventId && e.DeletedAt == null)) return "denied";
        }
        await db.RunAsync(RaceSql.ClearScopes, new RaceId(w.Id));
        foreach (var rule in change.Scopes.Distinct())
            await db.RunAsync(RaceSql.AddScope, new NewScope(Guid.CreateVersion7(), member.Id, rule.CarId, rule.EventId, rule.ExpiresAt));
        return "stored";
    }
}

public sealed class RaceRefused(string status) : Exception
{
    public string Status { get; } = status;
}
