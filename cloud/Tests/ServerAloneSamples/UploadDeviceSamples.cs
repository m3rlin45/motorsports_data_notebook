using InfernoCloud.Data;

namespace InfernoCloud.Tests;

// The same device id in both teams is intentional: selecting or revoking by id
// alone must fail the proof even with row policies switched off.
internal sealed class UploadDeviceSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world) =>
    [
        Reads(SignInSql.ListUploadDevices, new TeamAt(world.A.Team),
            new UploadDeviceRow(world.Device, "Uploader of alpha", world.When, world.When)),
        Writes(SignInSql.ApproveUploadDevice,
            new NewUploadDevice(world.A.Team, Guid.CreateVersion7(), world.OwnerMembership, World.MadeUp(), "New uploader"), 1),
        Writes(SignInSql.RevokeUploadDevice, new UploadDeviceAt(world.A.Team, world.Device), 1),
        Writes(SignInSql.AuditDeviceByOperator, new OperatorDeviceAudit(world.A.Team, Guid.CreateVersion7(), world.Device, "Uploader id"), 1),
        Writes(SignInSql.AuditUploadDevice,
            new UploadDeviceAudit(world.A.Team, Guid.CreateVersion7(), world.OwnerPerson, world.Device, "uploader approved", $"Uploader id {world.Device:D}"),
            1)
    ];
}
