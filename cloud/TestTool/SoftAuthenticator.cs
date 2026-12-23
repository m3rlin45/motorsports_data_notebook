using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace InfernoCloud.TestTool;

// A software authenticator for the test tool and the tests (after the committee's prototype, #434's review): one discoverable
// credential, ES256 or RS256, attestation "none", answering a registration's options and an assertion's as a
// browser's `PublicKeyCredential.toJSON()` writes the answer. Each part of an answer can be set wrong, to plant
// what a real authenticator or a page of another origin could send. An ES256 credential can be saved and used again.
public sealed class SoftAuthenticator(bool rs256 = false)
{
    public const byte Present = 0x01,
        Verified = 0x04,
        BackupEligible = 0x08,
        BackedUp = 0x10,
        Attested = 0x40;

    private readonly ECDsa? ec = rs256 ? null : ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly RSA? rsa = rs256 ? RSA.Create(2048) : null;

    public SoftAuthenticator(SavedPasskey saved)
        : this()
    {
        ec!.ImportPkcs8PrivateKey(saved.PrivateKey, out _);
        CredentialId = saved.CredentialId;
        UserHandle = saved.UserHandle;
    }

    public byte[] CredentialId { get; } = RandomNumberGenerator.GetBytes(16);

    public byte[]? UserHandle { get; private set; }

    public int Algorithm => rsa is null ? -7 : -257;

    public byte[] CoseKey
    {
        get
        {
            if (rsa is not null)
            {
                var parameters = rsa.ExportParameters(false);
                return
                [
                    0xA4,
                    0x01, 0x03,
                    0x03, 0x39, 0x01, 0x00,
                    0x20, 0x59, (byte)(parameters.Modulus!.Length >> 8), (byte)parameters.Modulus.Length, .. parameters.Modulus,
                    0x21, (byte)(0x40 + parameters.Exponent!.Length), .. parameters.Exponent,
                ];
            }

            var point = ec!.ExportParameters(false).Q;
            return [0xA5, 0x01, 0x02, 0x03, 0x26, 0x20, 0x01, 0x21, 0x58, 0x20, .. point.X!, 0x22, 0x58, 0x20, .. point.Y!];
        }
    }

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
        UserHandle = Base64Url.DecodeFromChars(options.GetProperty("user").GetProperty("id").GetString()!);
        var authenticatorData = AuthenticatorData(relyingParty, flags, 0);
        byte[] attestation =
        [
            0xA3,
            0x63, .. "fmt"u8, 0x64, .. "none"u8,
            0x67, .. "attStmt"u8, 0xA0,
            0x68, .. "authData"u8, .. ByteString(authenticatorData),
        ];
        var clientData = ClientData("webauthn.create", challenge, origin, crossOrigin);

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
            response["publicKey"] = Encode(rsa is not null ? rsa.ExportSubjectPublicKeyInfo() : ec!.ExportSubjectPublicKeyInfo());
            response["publicKeyAlgorithm"] = Algorithm;
            credential["authenticatorAttachment"] = "platform";
            credential["clientExtensionResults"] = new Dictionary<string, object> { ["credProps"] = new Dictionary<string, object> { ["rk"] = true } };
        }

        return JsonSerializer.Serialize(credential);
    }

    public string Assert(
        JsonElement options,
        string origin,
        uint count = 0,
        string? relyingParty = null,
        byte flags = Present | Verified,
        string? challenge = null,
        bool crossOrigin = false,
        byte[]? userHandle = null,
        bool noUserHandle = false,
        SoftAuthenticator? signedBy = null
    )
    {
        relyingParty ??= options.GetProperty("rpId").GetString()!;
        challenge ??= options.GetProperty("challenge").GetString()!;
        var authenticatorData = AuthenticatorData(relyingParty, flags, count);
        var clientData = ClientData("webauthn.get", challenge, origin, crossOrigin);
        var signature = (signedBy ?? this).Sign([.. authenticatorData, .. SHA256.HashData(clientData)]);

        var response = new Dictionary<string, object?>
        {
            ["clientDataJSON"] = Encode(clientData),
            ["authenticatorData"] = Encode(authenticatorData),
            ["signature"] = Encode(signature),
        };
        if (!noUserHandle)
        {
            response["userHandle"] = Encode(userHandle ?? UserHandle ?? throw new InvalidOperationException("The credential was never registered."));
        }

        return JsonSerializer.Serialize(
            new Dictionary<string, object>
            {
                ["id"] = Encode(CredentialId),
                ["rawId"] = Encode(CredentialId),
                ["type"] = "public-key",
                ["response"] = response,
                ["authenticatorAttachment"] = "platform",
                ["clientExtensionResults"] = new Dictionary<string, object>(),
            }
        );
    }

    public SavedPasskey Save() =>
        new(
            CredentialId,
            UserHandle ?? throw new InvalidOperationException("The credential was never registered."),
            (ec ?? throw new InvalidOperationException("Only an ES256 credential is saved.")).ExportPkcs8PrivateKey()
        );

    public static Guid UserHandleOf(JsonElement options) =>
        Guid.ParseExact(
            Encoding.UTF8.GetString(Base64Url.DecodeFromChars(options.GetProperty("user").GetProperty("id").GetString()!)),
            "D"
        );

    private byte[] Sign(byte[] data) =>
        rsa is not null
            ? rsa.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            : ec!.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

    private static byte[] ClientData(string type, string challenge, string origin, bool crossOrigin) =>
        JsonSerializer.SerializeToUtf8Bytes(
            new Dictionary<string, object>
            {
                ["type"] = type,
                ["challenge"] = challenge,
                ["origin"] = origin,
                ["crossOrigin"] = crossOrigin,
            }
        );

    private byte[] AuthenticatorData(string relyingParty, byte flags, uint count)
    {
        byte[] head = [.. SHA256.HashData(Encoding.UTF8.GetBytes(relyingParty)), flags, (byte)(count >> 24), (byte)(count >> 16), (byte)(count >> 8), (byte)count];
        if ((flags & Attested) == 0)
        {
            return head;
        }

        return [.. head, .. new byte[16], 0, (byte)CredentialId.Length, .. CredentialId, .. CoseKey];
    }

    private static byte[] ByteString(byte[] bytes) =>
        bytes.Length < 256 ? [0x58, (byte)bytes.Length, .. bytes] : [0x59, (byte)(bytes.Length >> 8), (byte)bytes.Length, .. bytes];

    private static string Encode(byte[] bytes) => Base64Url.EncodeToString(bytes);
}

/// <summary>A credential with its private key, as the tool's file keeps it (<see cref="UserFile"/>).</summary>
public sealed record SavedPasskey(byte[] CredentialId, byte[] UserHandle, byte[] PrivateKey);
