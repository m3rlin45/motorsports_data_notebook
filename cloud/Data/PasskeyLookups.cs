namespace InfernoCloud.Data;

/// <summary>
/// What the passkey library may ask of the database while a ceremony is made or answered (#434
/// B2), and nothing else: the sign-in service's store hands it these, inside the transaction of
/// the ceremony, on that transaction's one connection. The library asks them through ASP.NET Core
/// Identity's user manager, which the service builds over a store of these and nothing more.
/// </summary>
public interface IPasskeyLookups
{
    /// <summary>Whether an account has the id.</summary>
    Task<bool> AccountExistsAsync(Guid account);

    /// <summary>The account a passkey is of, by the passkey's id; null when no account has it.</summary>
    Task<Guid?> AccountOfCredentialAsync(byte[] credentialId);

    /// <summary>A passkey of the account, by the passkey's id; null when the account has no such passkey.</summary>
    Task<StoredPasskey?> PasskeyOfAsync(Guid account, byte[] credentialId);
}

/// <summary>A passkey as its row holds it: what an assertion is verified against.</summary>
/// <param name="CreatedAt">When it was saved (UTC).</param>
public sealed record StoredPasskey(byte[] PublicKey, long SignCount, bool IsBackupEligible, DateTime CreatedAt);

/// <summary>The lookups, as statements in a transaction of the sign-in service's.</summary>
internal sealed class PasskeyLookups(Transaction transaction) : IPasskeyLookups
{
    public async Task<bool> AccountExistsAsync(Guid account) =>
        (await transaction.ReadOneAsync(SignInSql.AccountExists, new AccountId(account))).IsTaken;

    public async Task<Guid?> AccountOfCredentialAsync(byte[] credentialId) =>
        (await transaction.ReadOptionalAsync(SignInSql.AccountOfCredential, new CredentialKey(credentialId)))?.UserId;

    public Task<StoredPasskey?> PasskeyOfAsync(Guid account, byte[] credentialId) =>
        transaction.ReadOptionalAsync(SignInSql.PasskeyOfAccount, new PasskeyKey(account, credentialId));
}
