using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace InfernoCloud.Tests;

/// <summary>
/// A software authenticator for the tests (after the committee's prototype, #434's review): one
/// discoverable ES256 credential, attestation "none", answering a registration's options as a
/// browser's <c>PublicKeyCredential.toJSON()</c> writes the answer. Each part of the answer can be
/// set wrong, to plant what a real authenticator or a page of another origin could send.
/// </summary>
public sealed class SoftAuthenticator
{
    /// <summary>The flags of the authenticator data: the user was present, was verified, and a credential is attested.</summary>
    public const byte Present = 0x01,
        Verified = 0x04,
        Attested = 0x40;

    private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public byte[] CredentialId { get; } = RandomNumberGenerator.GetBytes(16);

    /// <summary>The credential's public key, as COSE writes it (what the library stores).</summary>
    public byte[] CoseKey
    {
        get
        {
            var point = key.ExportParameters(false).Q;
            return [0xA5, 0x01, 0x02, 0x03, 0x26, 0x20, 0x01, 0x21, 0x58, 0x20, .. point.X!, 0x22, 0x58, 0x20, .. point.Y!];
        }
    }

    /// <summary>
    /// The answer to a registration's options (the <c>options</c> the open route answers).
    /// </summary>
    /// <param name="origin">The origin the browser says the page was at.</param>
    /// <param name="relyingParty">The relying-party ID hashed into the authenticator data; the options' own unless given.</param>
    /// <param name="flags">The authenticator data's flags.</param>
    /// <param name="challenge">The challenge signed for; the options' own unless given.</param>
    /// <param name="crossOrigin">Whether the browser says the page was in a frame of another origin.</param>
    /// <param name="browser">Whether to write what a browser's <c>toJSON()</c> adds beside what the library reads.</param>
    /// <param name="transports">The transports the browser reports (hybrid and internal unless given).</param>
    /// <param name="noTransports">Whether to write no transports at all, as a browser without <c>getTransports</c> does.</param>
    public string Register(
        JsonElement options,
        string origin,
        string? relyingParty = null,
        byte flags = Present | Verified | Attested,
        string? challenge = null,
        bool crossOrigin = false,
        bool browser = true,
        string[]? transports = null,
        bool noTransports = false
    )
    {
        relyingParty ??= options.GetProperty("rp").GetProperty("id").GetString()!;
        challenge ??= options.GetProperty("challenge").GetString()!;
        var authenticatorData = AuthenticatorData(relyingParty, flags);
        byte[] attestation =
        [
            0xA3,
            0x63, .. "fmt"u8, 0x64, .. "none"u8,
            0x67, .. "attStmt"u8, 0xA0,
            0x68, .. "authData"u8, 0x58, (byte)authenticatorData.Length, .. authenticatorData,
        ];
        var clientData = JsonSerializer.SerializeToUtf8Bytes(
            new Dictionary<string, object>
            {
                ["type"] = "webauthn.create",
                ["challenge"] = challenge,
                ["origin"] = origin,
                ["crossOrigin"] = crossOrigin,
            }
        );

        var response = new Dictionary<string, object>
        {
            ["clientDataJSON"] = Encode(clientData),
            ["attestationObject"] = Encode(attestation),
        };
        if (!noTransports)
        {
            response["transports"] = transports ?? ["hybrid", "internal"];
        }
        var credential = new Dictionary<string, object>
        {
            ["id"] = Encode(CredentialId),
            ["rawId"] = Encode(CredentialId),
            ["type"] = "public-key",
            ["response"] = response,
            ["clientExtensionResults"] = new Dictionary<string, object>(),
        };
        if (browser)
        {
            response["authenticatorData"] = Encode(authenticatorData);
            response["publicKey"] = Encode(key.ExportSubjectPublicKeyInfo());
            response["publicKeyAlgorithm"] = -7;
            credential["authenticatorAttachment"] = "platform";
            credential["clientExtensionResults"] = new Dictionary<string, object> { ["credProps"] = new Dictionary<string, object> { ["rk"] = true } };
        }

        return JsonSerializer.Serialize(credential);
    }

    /// <summary>The WebAuthn user handle the options carry: the new account's id.</summary>
    public static Guid UserHandle(JsonElement options) =>
        Guid.ParseExact(
            Encoding.UTF8.GetString(Base64Url.DecodeFromChars(options.GetProperty("user").GetProperty("id").GetString()!)),
            "D"
        );

    private byte[] AuthenticatorData(string relyingParty, byte flags)
    {
        byte[] head = [.. SHA256.HashData(Encoding.UTF8.GetBytes(relyingParty)), flags, 0, 0, 0, 0];
        if ((flags & Attested) == 0)
        {
            return head;
        }

        return [.. head, .. new byte[16], 0, (byte)CredentialId.Length, .. CredentialId, .. CoseKey];
    }

    private static string Encode(byte[] bytes) => Base64Url.EncodeToString(bytes);
}
