using Npgsql;

namespace InfernoCloud.Data;

public sealed record DeviceGrant(Guid Id, Guid TeamId, string TeamName);

public sealed record DeviceTransfer(Guid TeamId, Guid Id, string Status, long Size, string Sha256, string? SessionUrl);

/// <summary>The upload helper's database access, with no direct rights on team tables.</summary>
public sealed class DeviceDatabase(MainDatabase database)
{
    internal const string Role = "device_role";

    public Task<DeviceGrant?> ContactAsync(byte[] hash, CancellationToken cancel) =>
        database.InTransactionAsync(Role, transaction => AdmitAsync(transaction, () =>
            transaction.WayInWriteAsync<DeviceGrant>(Security.Ordinary, "select * from guard.device_contact(@Hash)", new { Hash = hash })), cancel);

    public Task<DeviceTransfer?> ReserveAsync(byte[] hash, Guid device, string sha256, long size, string name, long modifiedMs, long quota, CancellationToken cancel) =>
        database.InTransactionAsync(Role, transaction => AdmitAsync(transaction, () =>
            transaction.WayInWriteAsync<DeviceTransfer>(
                Security.Ordinary, "select * from guard.device_reserve(@Hash, @Device, @Id, @Sha256, @Size, @Name, @ModifiedMs, @Quota)",
                new { Hash = hash, Device = device, Id = Guid.CreateVersion7(), Sha256 = sha256, Size = size, Name = name, ModifiedMs = modifiedMs, Quota = quota })), cancel);

    public Task<DeviceTransfer?> AttachAsync(byte[] hash, Guid device, Guid id, string url, CancellationToken cancel) =>
        database.InTransactionAsync(Role, transaction => AdmitAsync(transaction, () =>
            transaction.WayInWriteAsync<DeviceTransfer>(Security.Ordinary, "select * from guard.device_attach(@Hash, @Device, @Id, @Url)",
                new { Hash = hash, Device = device, Id = id, Url = url })), cancel);

    public Task<DeviceTransfer?> ReadAsync(byte[] hash, Guid device, Guid id, CancellationToken cancel) =>
        database.InTransactionAsync(Role, transaction => AdmitAsync(transaction, () =>
            transaction.WayInWriteAsync<DeviceTransfer>(Security.Ordinary, "select * from guard.device_lookup(@Hash, @Device, @Id)",
                new { Hash = hash, Device = device, Id = id })), cancel);

    public Task<DeviceTransfer?> StoreAsync(byte[] hash, Guid device, Guid id, CancellationToken cancel) =>
        database.InTransactionAsync(Role, transaction => AdmitAsync(transaction, () =>
            transaction.WayInWriteAsync<DeviceTransfer>(Security.Ordinary, "select * from guard.device_store(@Hash, @Device, @Id)",
                new { Hash = hash, Device = device, Id = id })), cancel);

    public Task<DeviceTransfer?> CloseAsync(byte[] hash, Guid device, Guid id, CancellationToken cancel) =>
        database.InTransactionAsync(Role, transaction => AdmitAsync(transaction, () =>
            transaction.WayInWriteAsync<DeviceTransfer>(Security.Ordinary, "select * from guard.device_close(@Hash, @Device, @Id)",
                new { Hash = hash, Device = device, Id = id })), cancel);

    private static async Task<T?> AdmitAsync<T>(Transaction transaction, Func<Task<T>> work) where T : class
    {
        try
        {
            return await work();
        }
        catch (PostgresException refused) when (refused.SqlState == TeamDatabase.GuardState && refused.MessageText == TeamDatabase.GuardRefused)
        {
            transaction.Abandon();
            return null;
        }
    }
}
