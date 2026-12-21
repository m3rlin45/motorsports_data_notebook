using System.Text.Json;
using System.Text.Json.Serialization;
using InfernoCloud.Data;

namespace InfernoCloud.SignIn;

/// <summary>Copies security changes to the primary ledger and the independently administered
/// vault. Every attempt has its own immutable object name, so an ambiguous upload can safely
/// be retried even by an identity with create-only access.</summary>
public sealed class StorageSecurityLedger(StorageOperatorLog source, StorageOperatorLog? vault) : ISecurityLedgerWriter
{
    public const string SourceVariable = "INFERNO_SECURITY_LEDGER";
    public const string VaultVariable = "INFERNO_VAULT_LEDGER";

    public bool HasIndependentBucket => vault is not null;

    public static StorageSecurityLedger? FromEnvironment()
    {
        var source = Environment.GetEnvironmentVariable(SourceVariable);
        var vault = Environment.GetEnvironmentVariable(VaultVariable);
        if (string.IsNullOrEmpty(source))
        {
            if (!string.IsNullOrEmpty(vault))
            {
                throw new InvalidOperationException("The independent security ledger has no source bucket configured.");
            }
            return null;
        }
        if (source == vault)
        {
            throw new InvalidOperationException("The independent security ledger must be a separate bucket.");
        }
        return new StorageSecurityLedger(
            new StorageOperatorLog(source, ResendMail.Handler()),
            string.IsNullOrEmpty(vault) ? null : new StorageOperatorLog(vault, ResendMail.Handler())
        );
    }

    public async Task<LedgerCopies> WriteAsync(SecurityLedgerEvent change, CancellationToken cancel)
    {
        var name = $"security/{change.Id:D}/{Guid.CreateVersion7():D}.json";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(change, SecurityLedgerJson.Default.SecurityLedgerEvent);
        var copied = change.CopiedAt is not null || await CopyAsync(source, name, bytes, cancel);
        var protectedCopy = change.ProtectedAt is not null || (vault is not null && await CopyAsync(vault, name, bytes, cancel));
        return new LedgerCopies(copied, protectedCopy);
    }

    private static async Task<bool> CopyAsync(StorageOperatorLog bucket, string name, byte[] bytes, CancellationToken cancel)
    {
        try
        {
            await bucket.WriteAsync(name, bytes, cancel);
            return true;
        }
        catch (OperatorLogFailed failure)
        {
            Console.Error.WriteLine($"Security ledger copy to {bucket.Bucket} incomplete ({failure.Message}).");
            return false;
        }
    }

    public void Dispose()
    {
        source.Dispose();
        vault?.Dispose();
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SecurityLedgerEvent))]
internal sealed partial class SecurityLedgerJson : JsonSerializerContext;
