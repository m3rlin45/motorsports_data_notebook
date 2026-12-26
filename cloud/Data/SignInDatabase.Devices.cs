namespace InfernoCloud.Data;

public sealed partial class SignInDatabase
{
    public Task<ViewResult<IReadOnlyList<UploadDevice>>> ReadUploadDevicesAsync(byte[] view, byte[] binding, CancellationToken cancel, byte[]? client = null) =>
        ReadViewAsync<IReadOnlyList<UploadDevice>>(
            view,
            binding,
            async (transaction, session, actor) =>
                CanManageDevices(actor.Role, actor.Scoped)
                    ? new ViewResult<IReadOnlyList<UploadDevice>>.Done(
                        [.. (await transaction.ReadAsync(SignInSql.ListUploadDevices, new TeamAt(session.TeamId)))
                            .Select(row => new UploadDevice(row.Id, row.Name, Utc(row.CreatedAt), Utc(row.LastSeenAt)))]
                    )
                    : new ViewResult<IReadOnlyList<UploadDevice>>.Forbidden(),
            cancel,
            client
        );

    /// <summary>Approve a new uploader, bound to the pass's current team and membership.</summary>
    public Task<SignInStep<Guid>> ApproveUploadDeviceAsync(byte[] pass, byte[] hash, string name, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (await HoldDeviceStepAsync(transaction, pass) is not { } actor)
                {
                    return Refuse<Guid>("a fresh team pass of an unscoped member allowed to manage uploaders is required");
                }

                var id = Guid.CreateVersion7();
                if (await transaction.RunAsync(SignInSql.ApproveUploadDevice, new NewUploadDevice(actor.Team, id, actor.Membership, hash, name)) != 1)
                {
                    return Refuse<Guid>("an uploader needs a new pairing code");
                }

                await AuditDeviceAsync(transaction, actor, id, "uploader approved");
                return new SignInStep<Guid>.Done(id);
            },
            cancel
        );

    public Task<SignInStep<Guid>> RevokeUploadDeviceAsync(byte[] pass, Guid id, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (await HoldDeviceStepAsync(transaction, pass) is not { } actor)
                {
                    return Refuse<Guid>("a fresh team pass of an unscoped member allowed to manage uploaders is required");
                }

                if (await transaction.RunAsync(SignInSql.RevokeUploadDevice, new UploadDeviceAt(actor.Team, id)) != 1)
                {
                    return Refuse<Guid>("the uploader is not active in the pass's team");
                }

                await AuditDeviceAsync(transaction, actor, id, "uploader revoked");
                return new SignInStep<Guid>.Done(id);
            },
            cancel
        );

    private static async Task<ActingMember?> HoldDeviceStepAsync(Transaction transaction, byte[] pass)
    {
        if (await HoldMembersStepAsync(transaction, pass, []) is not { } actor ||
            !CanManageDevices(actor.Role, actor.Scoped) ||
            !(await transaction.ReadOneAsync(SignInSql.PassIsFresh, PassFreshness.Of(pass))).IsTaken)
        {
            return null;
        }

        return actor;
    }

    private static Task<int> AuditDeviceAsync(Transaction transaction, ActingMember actor, Guid device, string action) =>
        transaction.RunAsync(SignInSql.AuditByPerson,
            new PersonAudit(actor.Team, Guid.CreateVersion7(), actor.Person, device, "device", action, $"Uploader id {device:D}"));

    private static bool CanManageDevices(string role, bool scoped) => !scoped && role is "owner" or "admin" or "engineer";
}

public sealed record UploadDevice(Guid Id, string Name, DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt);
