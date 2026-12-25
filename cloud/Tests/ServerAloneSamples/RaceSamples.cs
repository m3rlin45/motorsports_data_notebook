using InfernoCloud.Data;
namespace InfernoCloud.Tests;

internal sealed class RaceSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var carRow = new Car(world.Upload, "Car", null, null, null, null, null, null, 1L);
        yield return Writes(RaceSql.InsertCar, carRow with { Id = world.ExpiredUpload }, 1);
        yield return Writes(RaceSql.UpdateCar, carRow with { RowVersion = 2 }, 1);
        yield return Reads(RaceSql.Cars, None.Value, carRow);
        var eventRow = new RaceEvent(world.Upload, "Meeting", "practice", "Asia/Tokyo", "2026-01-01", "2026-01-02", null, null, 1L);
        yield return Writes(RaceSql.InsertEvent, eventRow with { Id = world.ExpiredUpload }, 1);
        yield return Writes(RaceSql.UpdateEvent, eventRow with { RowVersion = 2 }, 1);
        yield return Reads(RaceSql.Events, None.Value, eventRow);
        var sessionRow = new RaceSession(world.Upload, world.Upload, "Session", "practice", 1, null, null, null, null, null, null, null, null, null, 1L);
        yield return Writes(RaceSql.InsertSession, sessionRow with { Id = world.ExpiredUpload }, 1);
        yield return Writes(RaceSql.UpdateSession, sessionRow with { RowVersion = 2 }, 1);
        yield return Reads(RaceSql.Sessions, None.Value, sessionRow);
        var stintRow = new Stint(world.Upload, world.Upload, 1, "planned", world.Upload, world.OwnerPerson, null, null, null, null, null, null, 1L);
        yield return Writes(RaceSql.InsertStint, stintRow with { Id = world.ExpiredUpload }, 1);
        yield return Writes(RaceSql.UpdateStint, stintRow with { RowVersion = 2 }, 1);
        yield return Reads(RaceSql.Stints, None.Value, stintRow);
        var personRow = new RacePerson(world.OwnerPerson, "Owner of alpha", null, 1L);
        yield return Writes(RaceSql.InsertPerson, personRow with { Id = world.ExpiredUpload }, 1);
        yield return Writes(RaceSql.UpdatePerson, personRow with { RowVersion = 2 }, 1);

        yield return Reads(RaceSql.People, None.Value,
            personRow,
            new RacePerson(world.InvitedPerson, "Invited to alpha", null, 1L),
            new RacePerson(world.FirstPerson, "First member of alpha", null, 1L),
            new RacePerson(world.SecondPerson, "Second member of alpha", world.When, 1L),
            new RacePerson(world.FormerPerson, "Former member of alpha", null, 1L),
            new RacePerson(world.SupportTeamPerson, "Inferno Racing support (Support of the list)", null, 1L),
            new RacePerson(world.SupportEndedPerson, "Inferno Racing support (earlier)", null, 1L));
        yield return Reads(RaceSql.Version, None.Value, new RaceVersion(world.A.Team, 0));
        yield return Writes(RaceSql.Advance, None.Value, 1);
        yield return Reads(RaceSql.Members, None.Value,
            new RaceMember(world.OwnerMembership, world.OwnerPerson, "owner", false),
            new RaceMember(world.FirstMembership, world.FirstPerson, "driver", false),
            new RaceMember(world.SecondMembership, world.SecondPerson, "viewer", false));
        var rule = new RaceScope(world.FirstMembership, world.Upload, null, null);
        yield return Reads(RaceSql.Scopes, None.Value, rule);
        yield return Writes(RaceSql.ClearScopes, new RaceId(world.FirstMembership), 1);
        yield return Writes(RaceSql.AddScope, new NewScope(world.ExpiredUpload, rule.MemberId, rule.CarId, null, null), 1);
        yield return Reads(RaceSql.Purged, None.Value, new RaceId(world.ExpiredUpload));
        yield return Reads(RaceSql.Receipt, new RaceId(world.Upload), new RaceDigest(world.OwnerMembership, world.A.Name, "stored"));
        yield return Writes(RaceSql.Record, new RaceReceipt(world.ExpiredUpload, world.OwnerMembership, world.OwnerPerson, world.Upload, "car", "test", "stored", null, null, 2L), 1);
    }
}
