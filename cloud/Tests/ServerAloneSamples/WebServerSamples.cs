using InfernoCloud.Data;

namespace InfernoCloud.Tests;

internal sealed class WebServerSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var upload = new RawUpload(world.Upload, TwoTeams.RawHash, 100, "alpha.xrk", null, world.OwnerPerson,
            world.When, world.When.AddHours(24), "uploading", null);
        RawFileSummary[] files =
        [
            new(world.StoredUpload, "alpha-stored.xrk", 10, "stored", "Owner of alpha", world.When, world.When, null, "failed", "stopped", null, 1000),
            new(world.Upload, "alpha.xrk", 100, "uploading", "Owner of alpha", world.When, null),
        ];
        return
        [
            Reads(TeamSql.PersonName, new PersonAt(world.OwnerPerson), new Named("Owner of alpha")),
            Reads(TeamSql.LockUploads, None.Value, new UploadLock(world.A.Team)),
            Writes(TeamSql.ExpireRawUpload, new RawHash(TwoTeams.ExpiredHash), 1),
            Writes(TeamSql.RetireRawUpload, new RawAccess(world.Upload, world.OwnerPerson), 1),
            Reads(TeamSql.RawUploadByHash, new RawHashForPerson(TwoTeams.RawHash, world.OwnerPerson), upload),
            Reads(TeamSql.RawQuota, new RawQuotaRequest(50, 195), new RawQuota(true))
                .Or(new RawQuotaRequest(51, 195), new RawQuota(false)),
            Writes(TeamSql.ReserveRawUpload, new RawReservation(world.First, new string('c', 64), 50, "new.xrk", 123,
                world.OwnerPerson, world.When, world.When.AddHours(24)), 1),
            Reads(TeamSql.ReadRawUpload, new RawAccess(world.Upload, world.OwnerPerson), upload),
            Reads(TeamSql.ListRawFiles, new RawPageAt(world.OwnerPerson, null), files.OrderByDescending(file => file.Id).ToArray())
                .Or(new RawPageAt(world.OwnerPerson, null, true),
                    new RawFileSummary(world.DeletedUpload, "alpha-deleted.xrk", 10, "deleted", "Owner of alpha", world.When, world.When, world.When)),
            Reads(TeamSql.WasPurged, new RawHash(TwoTeams.PurgedHash), new RawPurged(true))
                .Or(new RawHash(TwoTeams.OtherPurgedHash), new RawPurged(false)),
            Writes(TeamSql.ForgetPurge, new RawHash(TwoTeams.PurgedHash), 1),
            Reads(TeamSql.LifecycleFile, new RawFileAt(world.StoredUpload), new RawDigest(TwoTeams.StoredHash)),
            Reads(TeamSql.FailedImport, new RawFileAt(world.StoredUpload), new RawDigest(TwoTeams.StoredHash)),
            Writes(TeamSql.DeleteRawFile, new RawFileAt(world.StoredUpload), 1),
            Reads(TeamSql.UploadersWithFiles, None.Value, new SendingUploader(world.Device, "Uploader of alpha", "Owner of alpha", 1, world.When, world.When)),
            Reads(TeamSql.CountSent, new SentSince(world.Device, world.When), new SentCount(1)).Or(new SentSince(world.Device, world.Later), new SentCount(0)),
            Writes(TeamSql.DeleteSent, new SentSince(world.Device, world.When), 1),
            Writes(TeamSql.RestoreRawFile, new RawFileAt(world.DeletedUpload), 1),
            Writes(TeamSql.RememberPurge, new RawPurge(world.First, TwoTeams.StoredHash), 1),
            Writes(TeamSql.PurgeRawFile, new RawFileAt(world.DeletedUpload), 1),
            Writes(TeamSql.AttachRawSession, new RawSession(world.Upload, world.OwnerPerson, "https://example.test/session"), 1),
            Writes(TeamSql.StoreRawUpload, new RawAccess(world.Upload, world.OwnerPerson), 1),
        ];
    }
}
