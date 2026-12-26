using System.Text.Json;
using InfernoCloud.Data;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class RaceTests(TestCluster cluster)
{
    [Fact]
    public async Task PlanningIsTeamBoundAndRetirementAndRestoresKeepTheirIdentities()
    {
        var cancel = TestContext.Current.CancellationToken;
        await World.DeployAsync(cluster, cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", cancel);
        var other = await World.MakeTeamAsync(cluster, "bravo", cancel);
        await using var database = cluster.Service(TestCluster.Logins.Server);
        var teams = new TeamDatabase(database);
        async Task<string> Send(RaceWrite write, TeamOf? actor = null)
        {
            var entry = await teams.InRequestAsync((actor ?? team).Hash, Permissions.RaceWrite, request => new RaceStore(request).WriteAsync(write), cancel);
            return Assert.IsType<Entry<string>.Admitted>(entry).Answer;
        }
        async Task<RaceSnapshot> Read(TeamOf actor)
        {
            var entry = await teams.InRequestAsync(actor.Hash, Permissions.RaceRead, request => new RaceStore(request).ReadAsync(), cancel);
            return Assert.IsType<Entry<RaceSnapshot?>.Admitted>(entry).Answer!;
        }
        RaceWrite Add(string kind, object data) => new(team.Team, team.Person, team.Membership, Guid.NewGuid(), kind, Guid.NewGuid(), JsonSerializer.SerializeToElement(data));
        RaceWrite Change(RaceWrite item, string kind, long version, object data) => item with
        {
            OperationId = Guid.NewGuid(),
            Kind = kind,
            ExpectedVersion = version,
            Data = JsonSerializer.SerializeToElement(data)
        };
        var car = Add("car", new { name = " B ", chassisNumber = "001-AB" });
        Assert.Equal("denied", await Send(car, other));
        Assert.Equal("stored", await Send(car));
        Assert.Equal("stored", await Send(car));
        Assert.Equal("denied", await Send(car with { Id = Guid.NewGuid() }));
        Assert.Empty((await Read(other)).Cars);
        var driver = Add("person", new { name = "Lee" });
        var race = Add("event", new { name = "Tsukuba", kind = "practice", timeZone = "Asia/Tokyo", startsOn = "2026-01-01", endsOn = "2026-01-02" });
        var session = Add("session", new { eventId = race.Id, name = "Practice", kind = "practice", ord = 1, plans = "  **Warm up**\n\n- Pit  " });
        var stint = Add("stint", new { sessionId = session.Id, ord = 1, state = "planned", driverId = driver.Id, carId = car.Id, plannedStart = "2026-01-01T00:00:00Z", plannedEnd = "2026-01-01T00:15:00Z" });
        foreach (var edit in new[] { driver, race, session, stint }) Assert.Equal("stored", await Send(edit));
        Assert.Empty((await Read(other)).Sessions);
        var before = await Read(team);
        Assert.Equal("**Warm up**\n\n- Pit", Assert.Single(before.Sessions).Plans);
        Assert.Equal("001-AB", Assert.Single(before.Cars).ChassisNumber);
        Assert.Equal(stint.Id, Assert.Single(before.Stints).Id);
        Assert.Equal("stored", await Send(Change(car, "retire", 1, new { })));
        var stale = Change(car, "car", 1, new { name = "Renamed" });
        Assert.Equal("conflict", await Send(stale));
        Assert.Equal("conflict", await Send(stale));
        Assert.Equal("denied", await Send(stint with { OperationId = Guid.NewGuid(), Id = Guid.NewGuid() }));
        Assert.Equal("stored", await Send(Change(session, "delete", 1, new { type = "session" })));
        Assert.Empty((await Read(team)).Stints);
        Assert.Equal("stored", await Send(Change(session, "restore", 2, new { type = "session" })));
        var after = await Read(team);
        Assert.Equal("**Warm up**\n\n- Pit", Assert.Single(after.Sessions).Plans);
        Assert.Equal(before.DataVersion + 3, after.DataVersion);
        Assert.Equal(car.Id, Assert.Single(after.Stints).CarId);
        Assert.NotNull(Assert.Single(after.Cars).RetiredAt);

        var legacy = Change(session, "session", 3, new { eventId = race.Id, name = "Practice", kind = "practice", ord = 1 });
        Assert.Equal("stored", await Send(legacy));
        var preserved = Assert.Single((await Read(team)).Sessions);
        Assert.Equal("**Warm up**\n\n- Pit", preserved.Plans);
        var revised = Change(session, "session", 4, new { eventId = race.Id, name = "Practice", kind = "practice", ord = 1, plans = " *Test braking* " });
        Assert.Equal("stored", await Send(revised));
        Assert.Equal("conflict", await Send(legacy with { OperationId = Guid.NewGuid() }));
        var edited = Assert.Single((await Read(team)).Sessions);
        Assert.Equal("*Test braking*", edited.Plans);

        var reader = await World.AddMemberAsync(cluster, team, "Driver", "driver", cancel);
        await World.AsSignInAsync(cluster, connection => connection.RunAsync(
            "update team.membership set scoped=true where team_id=@team and id=@member",
            cancel, ("team", team.Team), ("member", reader.Membership)), cancel);
        var member = Assert.Single((await Read(team)).Members, m => m.Id == reader.Membership);
        var actor = team with { Hash = await World.SignInAsync(cluster, team.Team, reader.User, cancel), Membership = reader.Membership, Person = member.PersonId };
        Assert.Empty((await Read(actor)).Stints);
        Assert.Empty((await Read(actor)).Sessions);
        var grant = Add("scope", new { scoped = true, scopes = new[] { new { carId = car.Id, eventId = race.Id } } }) with { Id = reader.Membership, ExpectedVersion = member.RowVersion };
        Assert.Equal("stored", await Send(grant));
        Assert.Equal(stint.Id, Assert.Single((await Read(actor)).Stints).Id);
        Assert.Equal("*Test braking*", Assert.Single((await Read(actor)).Sessions).Plans);
        var hidden = Add("car", new { name = "Hidden" });
        Assert.Equal("stored", await Send(hidden));
        Assert.DoesNotContain((await Read(actor)).Cars, c => c.Id == hidden.Id);
        Assert.Equal("stored", await Send(Change(stint, "stint", 1, new { sessionId = session.Id, ord = 1, state = "planned", carId = hidden.Id })));
        Assert.Empty((await Read(actor)).Stints);
        Assert.Empty((await Read(actor)).Cars);
        Assert.Equal("denied", await Send(grant with { MembershipId = reader.Membership, PersonId = member.PersonId }, actor));
        Assert.Equal("denied", await Send(car with { MembershipId = Guid.NewGuid() }));
        await using var jobs = cluster.Service(TestCluster.Logins.Jobs, pool: 1);
        var runner = new SystemDatabase(jobs);
        var projection = await runner.EnteredRowsAsync(team.Team, cancel);
        Assert.Contains("Practice", projection);
        Assert.DoesNotContain("*Test braking*", projection);
        var clear = Change(session, "session", 5, new { eventId = race.Id, name = "Practice", kind = "practice", ord = 1, plans = " " });
        Assert.Equal("stored", await Send(clear));
        Assert.Null(Assert.Single((await Read(team)).Sessions).Plans);
        Assert.Equal("stored", await Send(Change(driver, "delete", 1, new { type = "person" })));
        Assert.Equal("stored", await Send(Change(session, "delete", 6, new { type = "session" })));
        Assert.Equal(0, await runner.PurgeRaceDataAsync(cancel));
        Assert.Empty((await Read(team)).Stints);
        Assert.Equal("stored", await Send(Change(session, "restore", 7, new { type = "session" })));
        Assert.Equal(stint.Id, Assert.Single((await Read(team)).Stints).Id);
        Assert.Equal("stored", await Send(Change(session, "delete", 8, new { type = "session" })));
        var waive = Change(session, "purge", 9, new { type = "session" });
        Assert.Equal("stored", await Send(waive));
        Assert.Equal("stored", await Send(waive));
        Assert.Equal("conflict", await Send(Change(session, "restore", 10, new { type = "session" })));
        Assert.Equal("stored", await Send(Change(driver, "purge", 2, new { type = "person" })));
        Assert.Equal("stored", await Send(Change(car, "delete", 2, new { type = "car" })));
        Assert.Equal("stored", await Send(Change(car, "purge", 3, new { type = "car" })));
        Assert.Equal(3, await runner.PurgeRaceDataAsync(cancel));
        Assert.Equal(0, await runner.PurgeRaceDataAsync(cancel));
        var cleaned = await Read(team);
        Assert.Empty(cleaned.Sessions);
        Assert.Empty(cleaned.Stints);
        Assert.Equal(hidden.Id, Assert.Single(cleaned.Cars).Id);
        Assert.Single(cleaned.Events);
        Assert.DoesNotContain(cleaned.People, row => row.Id == driver.Id);
        Assert.Empty((await Read(other)).Events);
        Assert.Equal("denied", await Send(session with { OperationId = Guid.NewGuid() }));
        Assert.Equal("denied", await Send(stint with { OperationId = Guid.NewGuid() }));
        Assert.Equal("denied", await Send(driver with { OperationId = Guid.NewGuid() }));
    }
}
