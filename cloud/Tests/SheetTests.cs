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
            var request = await new TeamDatabase(db).InRequestAsync(team.Hash, Permissions.RaceWrite, r => work(new RaceStore(r)), cancel);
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
}
