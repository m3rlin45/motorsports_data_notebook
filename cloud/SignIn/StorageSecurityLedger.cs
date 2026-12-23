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

    public Task<bool> WriteIntentAsync(SecurityLedgerOperation operation, CancellationToken cancel) =>
        vault is null
            ? Task.FromResult(false)
            : CopyAsync(vault, $"security/{operation.OperationId:D}/intent-{Guid.CreateVersion7():D}.json", Content(operation), cancel);

    public async Task<LedgerCopies> WriteCommittedAsync(SecurityLedgerOperation operation, CancellationToken cancel)
    {
        var name = $"{operation.OperationId:D}/committed-{Guid.CreateVersion7():D}.json";
        var bytes = Content(operation);
        var protectedCopy = vault is not null && await CopyAsync(vault, $"security/{name}", bytes, cancel);
        // A transfer from Tokyo preserves its archive namespace, so it cannot masquerade
        // as a direct Osaka intent or confirmation.
        var copied = await CopyAsync(source, $"source/{name}", bytes, cancel);
        return new LedgerCopies(copied, protectedCopy);
    }

    private static byte[] Content(SecurityLedgerOperation operation) =>
        JsonSerializer.SerializeToUtf8Bytes(operation, SecurityLedgerJson.Default.SecurityLedgerOperation);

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
        catch (Exception failure) when (failure is IOException or HttpRequestException)
        {
            Console.Error.WriteLine($"Security ledger copy to {bucket.Bucket} incomplete ({failure.GetType().Name}).");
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
[JsonSerializable(typeof(SecurityLedgerOperation))]
internal sealed partial class SecurityLedgerJson : JsonSerializerContext;
