namespace InfernoCloud.Data;

public interface IPasskeyLookups
{
    Task<bool> AccountExistsAsync(Guid account);

    Task<Guid?> AccountOfCredentialAsync(byte[] credentialId);

    Task<StoredPasskey?> PasskeyOfAsync(Guid account, byte[] credentialId);

    Task<IReadOnlyList<KeptPasskey>> PasskeysOfAsync(Guid account);
}

public sealed record StoredPasskey(byte[] PublicKey, long SignCount, bool IsBackupEligible, DateTime CreatedAt);

public sealed record KeptPasskey(byte[] CredentialId, byte[] PublicKey, long SignCount, bool IsBackupEligible, DateTime CreatedAt);

internal sealed class PasskeyLookups(Transaction transaction) : IPasskeyLookups
{
    public async Task<bool> AccountExistsAsync(Guid account) =>
        (await transaction.ReadOneAsync(SignInSql.AccountExists, new AccountId(account))).IsTaken;

    public async Task<Guid?> AccountOfCredentialAsync(byte[] credentialId) =>
        (await transaction.ReadOptionalAsync(SignInSql.AccountOfCredential, new CredentialKey(credentialId)))?.UserId;

    public Task<StoredPasskey?> PasskeyOfAsync(Guid account, byte[] credentialId) =>
        transaction.ReadOptionalAsync(SignInSql.PasskeyOfAccount, new PasskeyKey(account, credentialId));

    public async Task<IReadOnlyList<KeptPasskey>> PasskeysOfAsync(Guid account) =>
        await transaction.ReadAsync(SignInSql.CredentialsOfAccount, new AccountId(account));
}
