using System.Text.Json;

namespace InfernoCloud.Data;

public sealed record Choice(string Code, string LabelEn);

// PostgreSQL reports the two text arrays as Array. Pair them when building the client document.
public sealed record DisplayField(Guid Id, Guid TemplateId, string Key, string LabelEn, string Section, int DisplayOrder,
    string Position, string Type, string Scope, string? CanonicalUnit, string? DefaultUnit, string? CustomUnitLabel,
    decimal? Minimum, decimal? Maximum, decimal? Step, Choice[] Choices)
{
    internal static DisplayField From(SetupField row)
    {
        var codes = row.Codes.Cast<string>();
        var labels = row.LabelsEn.Cast<string>();
        return new(row.Id, row.TemplateId, row.Key, row.LabelEn, row.Section, row.DisplayOrder, row.Position, row.Type, row.Scope,
            row.CanonicalUnit, row.DefaultUnit, row.CustomUnitLabel, row.Minimum, row.Maximum, row.Step,
            codes.Zip(labels, (code, label) => new Choice(code, label)).ToArray());
    }
}

public partial record Stint
{
    public Guid? SetupVersionId { get; init; }
}

public partial record RaceSnapshot
{
    public IReadOnlyList<SetupTemplate> Templates { get; set; } = [];
    public IReadOnlyList<DisplayField> Fields { get; set; } = [];
    public IReadOnlyList<SetupVersion> Versions { get; set; } = [];
    public IReadOnlyList<SetupValue> Values { get; set; } = [];
    public IReadOnlyList<RunNote> Notes { get; set; } = [];
    public IReadOnlyList<MeasurementTemplate> MeasurementTemplates { get; set; } = [];
    public IReadOnlyList<MeasurementField> MeasurementFields { get; set; } = [];
    public IReadOnlyList<MeasurementGroup> Groups { get; set; } = [];
    public IReadOnlyList<Reading> Measurements { get; set; } = [];
}

public partial class RaceStore
{
    private static bool Visible(RaceSnapshot state, Guid? car, Guid? race, Guid? session, Guid? stint, Guid? version) =>
        (car.HasValue && state.Cars.Any(c => c.Id == car && c.DeletedAt == null))
        || (race.HasValue && state.Events.Any(e => e.Id == race && e.DeletedAt == null))
        || (session.HasValue && state.Sessions.Any(s => s.Id == session && s.DeletedAt == null))
        || (stint.HasValue && state.Stints.Any(s => s.Id == stint && s.DeletedAt == null))
        || (version.HasValue && state.Versions.Any(v => v.Id == version));

    private async Task LoadSetupAsync(RaceSnapshot state)
    {
        var bindings = (await db.ReadAsync(SheetSql.ReadSetupAssignment, None.Value)).ToDictionary(a => a.Id);
        state.Stints = state.Stints.Select(s => bindings.TryGetValue(s.Id, out var a)
            ? s with { SetupVersionId = a.SetupVersionId } : s).ToArray();
        var assigned = state.Stints.Where(s => s.DeletedAt == null).Select(s => s.SetupVersionId).ToHashSet();
        var versions = (await db.ReadAsync(SheetSql.ReadSetupVersion, None.Value))
            .Where(v => state.Scoped ? assigned.Contains(v.Id) : Visible(state, v.CarId, null, null, null, null)).ToArray();
        var ids = versions.Select(v => v.Id).ToHashSet();
        state.Versions = versions.Select(v => v.ForkedFromId is Guid p && !ids.Contains(p) ? v with { ForkedFromId = null } : v).ToArray();
        state.Values = (await db.ReadAsync(SheetSql.ReadSetupValue, None.Value)).Where(v => ids.Contains(v.SetupVersionId)).ToArray();
        state.Templates = (await db.ReadAsync(SheetSql.ReadSetupTemplate, None.Value)).Where(t => !state.Scoped || versions.Any(v => v.TemplateId == t.Id)).ToArray();
        state.Fields = (await db.ReadAsync(SheetSql.ReadSetupField, None.Value)).Where(f => !state.Scoped || state.Templates.Any(t => t.Id == f.TemplateId)).Select(DisplayField.From).ToArray();
        state.Notes = (await db.ReadAsync(SheetSql.ReadRunNote, None.Value))
            .Where(n => (!state.Scoped || n.StintId != null || n.SetupVersionId != null) && Visible(state, n.CarId, n.EventId, n.SessionId, n.StintId, n.SetupVersionId)).ToArray();
        state.Groups = (await db.ReadAsync(SheetSql.ReadMeasurementGroup, None.Value)).Where(g => Visible(state, null, null, g.SessionId, g.StintId, null)).ToArray();
        var groups = state.Groups.Select(g => g.Id).ToHashSet();
        state.Measurements = (await db.ReadAsync(SheetSql.ReadReading, None.Value)).Where(m => groups.Contains(m.GroupId)).ToArray();
        state.MeasurementTemplates = await db.ReadAsync(SheetSql.ReadMeasurementTemplate, None.Value);
        state.MeasurementFields = await db.ReadAsync(SheetSql.ReadMeasurementField, None.Value);
    }

    private async Task<string> ApplySetupAsync(RaceSnapshot state, RaceWrite write)
    {
        if (!state.CanEdit && !(state.Role == "driver" && write.Kind == "note")) return "denied";
        return write.Kind switch
        {
            "template" or "measurementTemplate" => await TemplateAsync(state, write, Parse<Sheet>(write.Data)),
            "setup" => await SaveAsync(state, write, Parse<Snapshot>(write.Data)),
            "assign" => await ChangeAsync(state, write, write.Id, Parse<Binding>(write.Data).SetupVersionId),
            "note" or "delete" or "restore" or "purge" => await NoteAsync(state, write),
            "group" => await ObserveAsync(state, write, Parse<Observation>(write.Data)),
            "correction" => await CorrectAsync(state, write, Parse<Correction>(write.Data)),
            _ => "invalid"
        };
    }

    private sealed record Sheet(string TemplateKey, int Version, string Name, Field[] Fields, string? Description);
    private sealed record Field(Guid Id, string Key, string LabelEn, string Section, int DisplayOrder, string Position, string Type,
        string? Scope, string? CanonicalUnit, string? DefaultUnit, string? CustomUnitLabel, decimal? Minimum, decimal? Maximum, decimal? Step, Choice[]? Choices);

    private static string Family(string? unit) => unit switch
    {
        "kPa" or "psi" or "bar" => "kPa",
        "°C" or "°F" => "°C",
        "L" or "mm" or "kg" => unit,
        null or "" => "",
        _ => throw new ArgumentException("Unknown unit")
    };

    internal static decimal Canonical(decimal value, string? unit, string? canonical)
    {
        if (Family(unit ?? canonical) != (canonical ?? "")) throw new ArgumentException("Incompatible unit");
        return unit switch
        {
            "psi" => value * 6.894757293168m,
            "bar" => value * 100,
            "°F" => (value - 32) * 5 / 9,
            _ => value
        };
    }

    private static bool ValidField(Field f, bool reading)
    {
        var choices = f.Choices ?? [];
        if (f.Key is null || string.IsNullOrWhiteSpace(f.Key) || string.IsNullOrWhiteSpace(f.LabelEn) || f.Id == Guid.Empty
            || f.Position is not ("car" or "axle" or "corner") || f.Type is not ("number" or "text" or "choice" or "boolean")
            || (reading && f.Type != "number") || (f.Type == "choice") != (choices.Length > 0)
            || choices.Any(c => c is null || string.IsNullOrWhiteSpace(c.Code) || string.IsNullOrWhiteSpace(c.LabelEn))
            || choices.DistinctBy(c => c.Code).Count() != choices.Length
            || (f.Scope ?? "vehicle") is not ("vehicle" or "environment")
            || (f.Scope == "environment" && (!reading || f.Position != "car"))
            || f.Minimum > f.Maximum || f.Step <= 0
            || Family(f.DefaultUnit ?? f.CanonicalUnit) != (f.CanonicalUnit ?? "")
            || (f.CustomUnitLabel != null && (f.CanonicalUnit != null || f.DefaultUnit != null))
            || (f.Type != "number" && (f.Minimum != null || f.Maximum != null || f.Step != null || f.CanonicalUnit != null || f.CustomUnitLabel != null))) return false;
        return (reading, f.Key) switch
        {
            (false, "compound") => f.Position == "corner" && f.Type == "choice",
            (false, "tyre_state") => f.Position == "corner" && f.Type == "choice" && choices.Select(c => c.Code).ToHashSet().SetEquals(["new", "used"]),
            (false, "target_hot_pressure") or (true, "pressure") => f.Position == "corner" && f.Type == "number" && f.CanonicalUnit == "kPa",
            (false, "damper") => f.Position == "corner" && f.Type == "number",
            (true, "temperature_inner" or "temperature_middle" or "temperature_outer") => f.Position == "corner" && f.CanonicalUnit == "°C",
            (true, "track_temperature" or "air_temperature") => f.Scope == "environment" && f.CanonicalUnit == "°C",
            _ => f.Key.StartsWith("custom_", StringComparison.Ordinal)
        };
    }

    private async Task<string> TemplateAsync(RaceSnapshot state, RaceWrite w, Sheet sheet)
    {
        bool reading = w.Kind == "measurementTemplate";
        if (state.Scoped || string.IsNullOrWhiteSpace(sheet.TemplateKey) || string.IsNullOrWhiteSpace(sheet.Name)
            || sheet.Fields is not { Length: > 0 } || sheet.Fields.Any(f => f is null || !ValidField(f, reading))
            || sheet.Fields.DistinctBy(f => f.Id).Count() != sheet.Fields.Length || sheet.Fields.DistinctBy(f => f.Key).Count() != sheet.Fields.Length) return "invalid";
        int current = reading ? state.MeasurementTemplates.Count(t => t.TemplateKey == sheet.TemplateKey) : state.Templates.Count(t => t.TemplateKey == sheet.TemplateKey);
        if (sheet.Version != current + 1) return "conflict";
        if (reading)
            await db.RunAsync(SheetSql.AddMeasurementTemplate, new MeasurementTemplate(w.Id, sheet.TemplateKey, sheet.Version, sheet.Name, sheet.Description, w.ClientAt, w.ClientClockOffsetMs, state.PersonId, 1));
        else
            await db.RunAsync(SheetSql.AddSetupTemplate, new SetupTemplate(w.Id, sheet.TemplateKey, sheet.Version, sheet.Name, sheet.Description, w.ClientAt, w.ClientClockOffsetMs, state.PersonId, 1));
        foreach (var f in sheet.Fields)
        {
            var choices = f.Choices ?? [];
            if (reading)
                await db.RunAsync(SheetSql.AddMeasurementField, new NewSheetField(f.Id, w.Id, f.Key, f.LabelEn, f.Section ?? "", f.DisplayOrder, f.Position, f.Type, f.Scope ?? "vehicle", f.CanonicalUnit, f.DefaultUnit, f.CustomUnitLabel, f.Minimum, f.Maximum, f.Step, [], [], w.ClientAt, w.ClientClockOffsetMs, state.PersonId, 1));
            else
                await db.RunAsync(SheetSql.AddSetupField, new NewSheetField(f.Id, w.Id, f.Key, f.LabelEn, f.Section ?? "", f.DisplayOrder, f.Position, f.Type, "vehicle", f.CanonicalUnit, f.DefaultUnit, f.CustomUnitLabel, f.Minimum, f.Maximum, f.Step, choices.Select(c => c.Code).ToArray(), choices.Select(c => c.LabelEn).ToArray(), w.ClientAt, w.ClientClockOffsetMs, state.PersonId, 1));
        }
        return "stored";
    }

    internal static bool Fits(string layout, string position) => layout switch
    {
        "car" => position == "car",
        "axle" => position is "front" or "rear",
        "corner" => position is "fl" or "fr" or "rl" or "rr",
        _ => false
    };

    private sealed record Snapshot(Guid CarId, Guid TemplateId, Guid? ForkedFromId, DateTime RecordedAt, string? Label, string? Reason, Guid? StintId, Cell[] Values);
    private sealed record Cell(Guid FieldId, string Position, decimal? NumberValue, string? TextValue, string? Unit);
    private sealed record Binding([property: System.Text.Json.Serialization.JsonRequired] Guid? SetupVersionId);

    private async Task<string> SaveAsync(RaceSnapshot state, RaceWrite w, Snapshot data)
    {
        var parent = state.Versions.FirstOrDefault(v => v.Id == data.ForkedFromId);
        if (state.Cars.All(c => c.Id != data.CarId || c.DeletedAt != null || c.RetiredAt != null)
            || state.Templates.All(t => t.Id != data.TemplateId) || (data.ForkedFromId != null && parent?.TemplateId != data.TemplateId)
            || (state.Scoped && (parent == null || data.StintId == null))) return "denied";
        if (data.RecordedAt.Kind != DateTimeKind.Utc || data.Values == null || data.Values.Any(c => c == null)
            || data.Values.DistinctBy(c => (c.FieldId, c.Position)).Count() != data.Values.Length) return "invalid";
        var fields = state.Fields.Where(f => f.TemplateId == data.TemplateId).ToDictionary(f => f.Id);
        var cells = state.Values.Where(c => c.SetupVersionId == data.ForkedFromId).ToDictionary(c => (c.FieldId, c.Position));
        foreach (var cell in data.Values)
        {
            if (!fields.TryGetValue(cell.FieldId, out var field) || !Fits(field.Position, cell.Position)) return "invalid";
            var key = (cell.FieldId, cell.Position);
            if (cell.NumberValue == null && cell.TextValue == null) { cells.Remove(key); continue; }
            decimal? number = null;
            if (field.Type == "number")
            {
                if (cell.NumberValue is not decimal raw || cell.TextValue != null) return "invalid";
                number = Canonical(raw, cell.Unit, field.CanonicalUnit);
                if (field.Key == "target_hot_pressure" && number <= 0) return "invalid";
            }
            else if (cell.NumberValue != null || string.IsNullOrWhiteSpace(cell.TextValue) || cell.Unit != null
                || (field.Type == "choice" && !field.Choices.Any(c => c.Code == cell.TextValue))
                || (field.Type == "boolean" && cell.TextValue is not ("true" or "false"))) return "invalid";
            cells[key] = new SetupValue(Guid.NewGuid(), data.TemplateId, w.Id, field.Id, cell.Position, number, cell.TextValue, w.ClientAt, w.ClientClockOffsetMs, state.PersonId, 1);
        }
        if (data.StintId is Guid stintId)
        {
            var stint = state.Stints.FirstOrDefault(s => s.Id == stintId && s.DeletedAt == null);
            if (stint == null || stint.CarId != data.CarId) return "denied";
            if (stint.RowVersion != w.ExpectedVersion || stint.State == "cancelled") return "conflict";
        }
        var version = new SetupVersion(w.Id, data.CarId, data.TemplateId, data.RecordedAt, state.PersonId, data.Label, data.ForkedFromId, w.ClientAt, w.ClientClockOffsetMs, state.PersonId, 1);
        await db.RunAsync(SheetSql.AddSetupVersion, version);
        foreach (var cell in cells.Values)
            await db.RunAsync(SheetSql.AddSetupValue, cell with { Id = Guid.NewGuid(), SetupVersionId = w.Id, ClientAt = w.ClientAt, ClientClockOffsetMs = w.ClientClockOffsetMs, EnteredBy = state.PersonId });
        if (!string.IsNullOrWhiteSpace(data.Reason))
            await db.RunAsync(SheetSql.AddRunNote, new RunNote(Guid.NewGuid(), null, null, null, null, w.Id, data.Reason, state.PersonId, data.RecordedAt, null, w.ClientAt, w.ClientClockOffsetMs, state.PersonId, 1));
        return data.StintId is Guid target ? await ChangeAsync(state, w, target, w.Id, version) : "stored";
    }

    private async Task<string> ChangeAsync(RaceSnapshot state, RaceWrite w, Guid target, Guid? id, SetupVersion? fresh = null)
    {
        var stint = state.Stints.FirstOrDefault(s => s.Id == target && s.DeletedAt == null);
        if (stint == null) return "denied";
        if (stint.RowVersion != w.ExpectedVersion) return "conflict";
        var result = await BindAsync(state, stint, id, fresh);
        if (result != "stored") return result;
        return await db.RunAsync(RaceSql.UpdateStint, stint with { RowVersion = stint.RowVersion + 1 }) == 1 ? "stored" : "conflict";
    }

    private async Task<string> AssignAsync(RaceSnapshot state, Stint stint, RaceWrite w)
    {
        if (!w.Data.TryGetProperty("setupVersionId", out var target))
            return state.Stints.Any(s => s.Id == stint.Id && s.SetupVersionId != null && s.CarId != stint.CarId) ? "invalid" : "stored";
        Guid? id = target.ValueKind == JsonValueKind.Null ? null : target.GetGuid();
        if (state.Stints.Any(s => s.Id == stint.Id && s.SetupVersionId == id && s.CarId == stint.CarId)) return "stored";
        return await BindAsync(state, stint, id, null);
    }

    private async Task<string> BindAsync(RaceSnapshot state, Stint stint, Guid? id, SetupVersion? fresh)
    {
        if (stint.State == "cancelled") return "conflict";
        if (id != null && (stint.CarId == null || (fresh ?? state.Versions.FirstOrDefault(v => v.Id == id))?.CarId != stint.CarId
            || state.Cars.All(c => c.Id != stint.CarId || c.RetiredAt != null || c.DeletedAt != null))) return "denied";
        return await db.RunAsync(SheetSql.SetAssignment, new SetupAssignment(stint.Id, id)) == 1 ? "stored" : "conflict";
    }

    private sealed record NoteBody(string Body, Guid? EventId, Guid? SessionId, Guid? StintId, Guid? CarId, Guid? SetupVersionId, DateTime? RecordedAt);

    private async Task<string> NoteAsync(RaceSnapshot state, RaceWrite w)
    {
        var note = state.Notes.FirstOrDefault(n => n.Id == w.Id);
        if (w.Kind == "note" && (w.ExpectedVersion ?? 0) == 0)
        {
            var data = Parse<NoteBody>(w.Data);
            if (new Guid?[] { data.EventId, data.SessionId, data.StintId, data.CarId, data.SetupVersionId }.Count(i => i != null) != 1
                || data.RecordedAt?.Kind != DateTimeKind.Utc || string.IsNullOrWhiteSpace(data.Body)) return "invalid";
            if (state.Scoped && data.StintId == null && data.SetupVersionId == null) return "denied";
            if (!state.CanEdit && !state.Stints.Any(s => s.Id == data.StintId && s.DriverId == state.PersonId)) return "denied";
            if (!Visible(state, data.CarId, data.EventId, data.SessionId, data.StintId, data.SetupVersionId)) return "denied";
            await db.RunAsync(SheetSql.AddRunNote, new RunNote(w.Id, data.EventId, data.SessionId, data.StintId, data.CarId, data.SetupVersionId, data.Body, state.PersonId, data.RecordedAt, null, w.ClientAt, w.ClientClockOffsetMs, state.PersonId, 1));
            return "stored";
        }
        if (note == null || (!state.CanEdit && (note.AuthorId != state.PersonId || !state.Stints.Any(s => s.Id == note.StintId && s.DriverId == state.PersonId)))) return "denied";
        if (w.Kind == "purge" && !state.Admin) return "denied";
        if (note.RowVersion != w.ExpectedVersion || (note.DeletedAt != null) != (w.Kind is "restore" or "purge") || note.DeletedAt <= DateTime.UtcNow.AddDays(-14)) return "conflict";
        var body = w.Kind == "note" ? Parse<NoteBody>(w.Data).Body : note.Body;
        if (string.IsNullOrWhiteSpace(body)) return "invalid";
        return await db.RunAsync(SheetSql.EditNote, new NoteEdit(w.Id, note.RowVersion, body, w.Kind == "delete" ? DateTime.UtcNow : w.Kind == "purge" ? DateTime.UtcNow.AddDays(-14) : null, state.PersonId, w.ClientAt, w.ClientClockOffsetMs)) == 1 ? "stored" : "conflict";
    }

    private sealed record Observation(Guid TemplateId, Guid? StintId, Guid? SessionId, DateTime MeasuredAt, string? Phase, ReadingData[] Measurements);
    private sealed record ReadingData(Guid FieldId, string Position, decimal? Value, string? Unit);
    private sealed record Correction(Guid SupersedesId, decimal? Value, string? Unit);

    private async Task<string> ObserveAsync(RaceSnapshot state, RaceWrite w, Observation group)
    {
        if ((group.StintId == null) == (group.SessionId == null) || group.MeasuredAt.Kind != DateTimeKind.Utc
            || (group.StintId == null ? group.Phase != null : group.Phase is not ("before_run" or "after_run" or "other"))
            || group.Measurements is not { Length: > 0 } || group.Measurements.Any(m => m == null)
            || group.Measurements.DistinctBy(m => (m.FieldId, m.Position)).Count() != group.Measurements.Length) return "invalid";
        if (!Visible(state, null, null, group.SessionId, group.StintId, null)) return "denied";
        var rows = new List<Reading>();
        var fields = state.MeasurementFields.Where(f => f.TemplateId == group.TemplateId).ToDictionary(f => f.Id);
        foreach (var m in group.Measurements)
        {
            if (!fields.TryGetValue(m.FieldId, out var field) || !Fits(field.Position, m.Position) || (field.Scope == "vehicle" && group.StintId == null)) return "invalid";
            if (m.Value is not decimal raw) return "invalid";
            var value = Canonical(raw, m.Unit, field.CanonicalUnit);
            if (field.Key == "pressure" && value <= 0) return "invalid";
            rows.Add(new Reading(Guid.NewGuid(), w.Id, group.TemplateId, m.FieldId, m.Position, value, field.CanonicalUnit ?? "", null, w.ClientAt, w.ClientClockOffsetMs, state.PersonId, 1));
        }
        await db.RunAsync(SheetSql.AddMeasurementGroup, new MeasurementGroup(w.Id, group.TemplateId, group.StintId, group.SessionId, group.MeasuredAt, group.Phase, state.PersonId, w.ClientAt, w.ClientClockOffsetMs, state.PersonId, 1));
        foreach (var row in rows) await db.RunAsync(SheetSql.AddReading, row);
        return "stored";
    }

    private async Task<string> CorrectAsync(RaceSnapshot state, RaceWrite w, Correction correction)
    {
        var previous = state.Measurements.FirstOrDefault(m => m.Id == correction.SupersedesId);
        if (previous == null) return "denied";
        if (state.Measurements.Any(m => m.SupersedesId == previous.Id)) return "conflict";

        if (correction.Value is not decimal raw) return "invalid";
        var value = Canonical(raw, correction.Unit, previous.Unit);
        if (value <= 0 && state.MeasurementFields.Any(f => f.Id == previous.FieldId && f.Key == "pressure")) return "invalid";
        await db.RunAsync(SheetSql.AddReading, previous with { Id = w.Id, Value = value, SupersedesId = previous.Id, ClientAt = w.ClientAt, ClientClockOffsetMs = w.ClientClockOffsetMs, EnteredBy = state.PersonId });
        return "stored";
    }
}

