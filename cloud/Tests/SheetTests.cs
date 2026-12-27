using System.Text.Json;
using InfernoCloud.Data;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class SheetTests(TestCluster cluster)
{
    [Fact]
    public async Task ASharedVersionCanForkWhileCorrectionsPreserveTheOriginalObservation()
    {
        var cancel = TestContext.Current.CancellationToken;
        await World.DeployAsync(cluster, cancel);
        var team = await World.MakeTeamAsync(cluster, "sheet", cancel);
        await using var db = cluster.Service(TestCluster.Logins.Server);

        async Task<T> InTeam<T>(Func<RaceStore, Task<T>> work)
        {
            var request = await new TeamDatabase(db).InRequestAsync(team.Hash, r => work(new RaceStore(r)), cancel);
            return Assert.IsType<Entry<T>.Admitted>(request).Answer;
        }
        async Task<RaceSnapshot> Read() => Assert.IsType<RaceSnapshot>(await InTeam(s => s.ReadAsync()));
        var identity = await Read();
        RaceWrite Write(string kind, Guid id, object data, long? expected = null) => new(team.Team, team.Person, identity.MembershipId, Guid.NewGuid(), kind, id, JsonSerializer.SerializeToElement(data), expected);
        Task<string> Submit(RaceWrite w) => InTeam(s => s.WriteAsync(w));
        async Task Save(string kind, Guid id, object data, long? expected = null) => Assert.Equal("stored", await Submit(Write(kind, id, data, expected)));

        var at = new DateTime(2026, 1, 1, 9, 0, 0, DateTimeKind.Utc);
        var carId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await Save("car", carId, new { name = "Formula" });
        await Save("event", eventId, new { name = "Test", kind = "test", timeZone = "UTC", startsOn = "2026-01-01", endsOn = "2026-01-01" });
        await Save("session", sessionId, new { eventId, name = "Practice", kind = "practice", ord = 1 });
        await Save("stint", first, new { sessionId, carId, ord = 1, state = "planned" });
        await Save("stint", second, new { sessionId, carId, ord = 2, state = "planned" });

        var templateId = Guid.NewGuid();
        var fieldId = Guid.NewGuid();
        var v1 = Guid.NewGuid();
        var v2 = Guid.NewGuid();
        await Save("template", templateId, new
        {
            templateKey = "Formula",
            name = "Formula",
            version = 1,
            fields = new[]{
            new {id=fieldId,key="target_hot_pressure",labelEn="Pressure",position="corner",type="number",section="Tyres",canonicalUnit="kPa"}}
        });
        var values = new[] { new { fieldId, position = "fl", numberValue = 2m, unit = "bar" }, new { fieldId, position = "fr", numberValue = 2m, unit = "bar" } };
        await Save("setup", v1, new { templateId, carId, recordedAt = at, values });
        await Save("assign", first, new { setupVersionId = v1 }, 1);
        await Save("assign", second, new { setupVersionId = v1 }, 1);
        var fork = new { templateId, carId, recordedAt = at, forkedFromId = v1, stintId = second, values = new[] { new { fieldId, position = "fr", numberValue = 210 } } };
        Assert.Equal("conflict", await Submit(Write("setup", v2, fork, 1)));
        Assert.Single((await Read()).Versions);
        var op = Write("setup", v2, fork, 2);
        Assert.Equal("stored", await Submit(op));
        Assert.Equal("stored", await Submit(op));
        var snapshot = await Read();
        Assert.Equal(v1, snapshot.Stints.Single(s => s.Id == first).SetupVersionId);
        Assert.Equal(v2, snapshot.Stints.Single(s => s.Id == second).SetupVersionId);
        Assert.Equal(4, snapshot.Values.Count);
        Assert.Equal(200, snapshot.Values.Single(v => v.SetupVersionId == v2 && v.Position == "fl").NumberValue);
        Assert.Equal(210, snapshot.Values.Single(v => v.SetupVersionId == v2 && v.Position == "fr").NumberValue);

        var noteId = Guid.NewGuid();
        await Save("note", noteId, new { stintId = first, body = "Initial", recordedAt = at });
        await Save("note", noteId, new { body = "Changed" }, 1);
        Assert.Equal("conflict", await Submit(Write("note", noteId, new { body = "Stale" }, 1)));
        Assert.Equal("Changed", Assert.Single((await Read()).Notes).Body);

        var measurement = Guid.NewGuid();
        var pressure = Guid.NewGuid();
        await Save("measurementTemplate", measurement, new
        {
            templateKey = "Check",
            name = "Check",
            version = 1,
            fields = new[]{
            new {id=pressure,key="pressure",labelEn="Pressure",position="corner",type="number",section="Tyres",canonicalUnit="kPa"}}
        });
        var group = Guid.NewGuid();
        await Save("group", group, new { templateId = measurement, stintId = first, phase = "before_run", measuredAt = at, measurements = new[] { new { fieldId = pressure, position = "fl", value = 1.93m, unit = "bar" } } });
        var reading = Assert.Single((await Read()).Measurements);
        Assert.Equal(193, reading.Value);
        var edit = new { supersedesId = reading.Id, value = 192 };
        await Save("correction", Guid.NewGuid(), edit);
        Assert.Equal("conflict", await Submit(Write("correction", Guid.NewGuid(), edit)));
        snapshot = await Read();
        Assert.Equal(2, snapshot.Measurements.Count);
        Assert.Equal(192, snapshot.Measurements.Single(r => r.SupersedesId == reading.Id).Value);
        Assert.Equal(at, Assert.Single(snapshot.Groups).MeasuredAt);
    }

    [Fact]
    public void TelemetryKeepsTheAssignedTargetsAndLatestCellOfEachIndependentCheck()
    {
        var car = Guid.NewGuid();
        var run = Guid.NewGuid();
        var session = Guid.NewGuid();
        var saved = Guid.NewGuid();
        var form = Guid.NewGuid();
        var hot = Guid.NewGuid();
        var pressure = Guid.NewGuid();
        var air = Guid.NewGuid();
        var track = Guid.NewGuid();
        var at = new DateTime(2026, 5, 1, 9, 1, 0, DateTimeKind.Utc);
        var window = new ReviewWindow(Guid.NewGuid(), Guid.NewGuid(), run, session, Guid.NewGuid(), "UTC", car,
            Guid.NewGuid(), saved, null, at, at.AddMinutes(20), 0, 0, 1200000);
        var first = Guid.NewGuid();
        var repeat = Guid.NewGuid();
        var corrected = Guid.NewGuid();
        var earlier = Guid.NewGuid();
        var later = Guid.NewGuid();
        var nearby = Guid.NewGuid();
        var other = Guid.NewGuid();
        var wrongRun = Guid.NewGuid();
        MeasurementGroup Observation(Guid id, Guid? stint, Guid? practice, int delay) =>
            new(id, form, stint, practice, at.AddMinutes(delay), null, null, null, null, null, 1);
        Reading Read(Guid id, Guid group, Guid field, decimal value, Guid? prior = null) =>
            new(id, group, form, field, field == pressure ? "fl" : "car", value, field == pressure ? "kPa" : "°C",
                prior, null, null, null, 1);
        MeasurementField Field(Guid id, string key, string scope = "vehicle") =>
            new(id, form, key, "label", "", 1, scope == "vehicle" ? "corner" : "car", "number", scope,
                scope == "vehicle" ? "kPa" : "°C", null, null, null, null, null, Array.Empty<string>(), Array.Empty<string>(), null, null, null, 1);
        var original = Read(Guid.NewGuid(), first, pressure, 193);
        var state = new RaceSnapshot
        {
            TeamId = Guid.NewGuid(),
            TeamName = "A",
            MembershipId = Guid.NewGuid(),
            PersonId = Guid.NewGuid(),
            Role = "driver",
            Scoped = true,
            Sessions = [new(session, window.EventId, "Practice", "practice", 1, null, "dry", null, null, null, null, "private", null, 1)],
            Stints = [new Stint(run, session, 1, "running", car, null, null, null, at, window.End, null, null, 1) { SetupVersionId = saved }],
            Versions = [new(saved, car, form, at, null, "private", null, null, null, null, 1)],
            Fields = [new(hot, form, "target_hot_pressure", "", "", 1, "corner", "number", "vehicle", "kPa", null, null, null, null, null, [])],
            Values = [new(Guid.NewGuid(), form, saved, hot, "fl", 211m, null, null, null, null, 1),
                new(Guid.NewGuid(), form, Guid.NewGuid(), hot, "rr", 404m, null, null, null, null, 1)],
            MeasurementFields = [Field(pressure, "pressure"), Field(air, "air_temperature", "environment"), Field(track, "track_temperature", "environment")],
            Groups = [Observation(first, run, null, -4), Observation(repeat, run, null, -2),
                Observation(earlier, null, session, -6), Observation(later, null, session, 2),
                Observation(nearby, null, session, -2), Observation(other, null, Guid.NewGuid(), 0), Observation(wrongRun, Guid.NewGuid(), null, 0)],
            Measurements = [original, Read(corrected, first, pressure, 192, original.Id), Read(Guid.NewGuid(), repeat, pressure, 194),
                Read(Guid.NewGuid(), earlier, air, 12), Read(Guid.NewGuid(), later, air, 15),
                Read(Guid.NewGuid(), nearby, track, 30), Read(Guid.NewGuid(), first, track, 29),
                Read(Guid.NewGuid(), other, air, 42), Read(Guid.NewGuid(), wrongRun, air, 45)]
        };
        var payload = state.Engineering(window);
        using var context = JsonDocument.Parse(payload);
        var row = context.RootElement;
        var target = Assert.Single(row.GetProperty("targets").EnumerateArray());
        Assert.Equal(saved, target.GetProperty("version").GetGuid());
        Assert.Equal("211", target.GetProperty("target").GetString());
        Assert.Equal("fl", target.GetProperty("position").GetString());
        Assert.DoesNotContain("private", payload, StringComparison.Ordinal);
        Assert.Equal("dry", row.GetProperty("track").GetString());
        var checks = row.GetProperty("checks").EnumerateArray().Where(m => m.GetProperty("key").GetString() == "pressure").ToArray();
        Assert.Equal(["192", "194"], checks.Select(m => m.GetProperty("reading").GetString()).Order());
        Assert.Contains(checks, m => m.GetProperty("id").GetGuid() == corrected);
        var fields = row.GetProperty("conditions").EnumerateArray().ToDictionary(m => m.GetProperty("key").GetString()!);
        Assert.Equal(later, fields["air_temperature"].GetProperty("group").GetGuid());
        Assert.Equal(at.AddMinutes(2), fields["air_temperature"].GetProperty("at").GetDateTime());
        Assert.Equal(first, fields["track_temperature"].GetProperty("group").GetGuid());
        state.Measurements = [.. state.Measurements.Reverse()];
        Assert.Equal(payload, state.Engineering(window));
        Assert.NotEqual(payload, state.Engineering(window with { SetupVersionId = null }));
    }
}
