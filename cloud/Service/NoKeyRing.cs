using Microsoft.AspNetCore.DataProtection;

namespace InfernoCloud.Service;

/// <summary>
/// The Data Protection provider of every service (#434 B2): it refuses. No service holds a key
/// ring: the web app's cookie holds a token and nothing signed or encrypted, the sign-in host uses
/// no cookie, and the passkey library keeps its state in a row of the database. Anything that
/// would need a key ring (an anti-forgery token, a cookie handler, a protected value) fails where
/// it asks for one, in a test before it ships, rather than making a key ring of its own on a
/// container's disk. Registered first, so that the framework's own registration, which adds its
/// provider only where none is registered, leaves this one in place.
/// </summary>
public sealed class NoKeyRing : IDataProtectionProvider
{
    /// <summary>Always refuses.</summary>
    /// <exception cref="InvalidOperationException">Always.</exception>
    public IDataProtector CreateProtector(string purpose) =>
        throw new InvalidOperationException(
            $"Data Protection was asked for a protector ('{purpose}'), and no service of ours holds a key ring (#434 B2)."
        );
}
