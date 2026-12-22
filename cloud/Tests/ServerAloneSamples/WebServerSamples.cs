using InfernoCloud.Data;

namespace InfernoCloud.Tests;

internal sealed class WebServerSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var upload = new RawUpload(world.Upload, TwoTeams.RawHash, 100, "alpha.xrk", null, world.OwnerPerson,
            world.When, world.When.AddHours(24), "uploading", null);
        return
        [
            Reads(TeamSql.PersonName, new PersonAt(world.OwnerPerson), new Named("Owner of alpha")),
            Reads(TeamSql.LockUploads, None.Value, new UploadLock(world.A.Team)),
            Writes(TeamSql.ExpireRawUpload, new RawHash(TwoTeams.ExpiredHash), 1),
            Writes(TeamSql.RetireRawUpload, new RawAccess(world.Upload, world.OwnerPerson), 1),
            Reads(TeamSql.RawUploadByHash, new RawHashForPerson(TwoTeams.RawHash, world.OwnerPerson), upload),
            Reads(TeamSql.RawQuota, new RawQuotaRequest(50, 175), new RawQuota(true))
                .Or(new RawQuotaRequest(51, 175), new RawQuota(false)),
            Writes(TeamSql.ReserveRawUpload, new RawReservation(world.First, new string('c', 64), 50, "new.xrk", 123,
                world.OwnerPerson, world.When, world.When.AddHours(24)), 1),
            Reads(TeamSql.ReadRawUpload, new RawAccess(world.Upload, world.OwnerPerson), upload),
            Reads(TeamSql.ListRawFiles, new RawPageAt(world.OwnerPerson, null),
                new RawFileSummary(world.Upload, "alpha.xrk", 100, "uploading", "Owner of alpha", world.When, null)),
            Writes(TeamSql.AttachRawSession, new RawSession(world.Upload, world.OwnerPerson, "https://example.test/session"), 1),
            Writes(TeamSql.StoreRawUpload, new RawAccess(world.Upload, world.OwnerPerson), 1),
        ];
    }
}
