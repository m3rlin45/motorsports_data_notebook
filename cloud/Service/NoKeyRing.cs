using Microsoft.AspNetCore.DataProtection;

namespace InfernoCloud.Service;

public sealed class NoKeyRing : IDataProtectionProvider
{
    public IDataProtector CreateProtector(string purpose) =>
        throw new InvalidOperationException(
            $"Data Protection was asked for a protector ('{purpose}'), and no service of ours holds a key ring (#434 B2)."
        );
}
