using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace InfernoCloud.Tests;

/// <summary>
/// A software authenticator for the tests (after the committee's prototype, #434's review): one
/// discoverable credential, ES256 or RS256, attestation "none", answering a registration's options
/// and an assertion's as a browser's <c>PublicKeyCredential.toJSON()</c> writes the answer. Each
/// part of an answer can be set wrong, to plant what a real authenticator or a page of another
/// origin could send.
/// </summary>
/// <param name="rs256">
/// Whether the key is RSA (RS256, as Windows Hello commonly makes) rather than P-256 (ES256).
/// </param>
public sealed class SoftAuthenticator(bool rs256 = false)
{
    /// <summary>
    /// The flags of the authenticator data: the user was present, was verified, the credential is
    /// eligible for backup, is backed up, and a credential is attested.
    /// </summary>
    public const byte Present = 0x01,
        Verified = 0x04,
        BackupEligible = 0x08,
        BackedUp = 0x10,
        Attested = 0x40;

    private readonly ECDsa? ec = rs256 ? null : ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly RSA? rsa = rs256 ? RSA.Create(2048) : null;

    public byte[] CredentialId { get; } = RandomNumberGenerator.GetBytes(16);

    /// <summary>The user handle the credential was registered with, which it answers an assertion with.</summary>
    public byte[]? UserHandle { get; private set; }

    /// <summary>The COSE algorithm of the key: ES256 (-7) or RS256 (-257).</summary>
    public int Algorithm => rsa is null ? -7 : -257;

    /// <summary>The credential's public key, as COSE writes it (what the library stores).</summary>
    public byte[] CoseKey
    {
        get
        {
            if (rsa is not null)
            {
                var parameters = rsa.ExportParameters(false);
                // {1: 3 (RSA), 3: -257 (RS256), -1: n, -2: e}, in CTAP2's canonical order.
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

    /// <summary>
    /// The answer to a registration's options (the <c>options</c> the open route answers). The
    /// credential keeps the options' user handle, which an assertion answers with.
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

    /// <summary>
    /// The answer to an assertion's options (the <c>options</c> the begin route answers), signed
    /// by the credential's key, with the user handle it was registered with.
    /// </summary>
    /// <param name="origin">The origin the browser says the page was at.</param>
    /// <param name="count">The authenticator's signature counter.</param>
    /// <param name="relyingParty">The relying-party ID hashed into the authenticator data; the options' own unless given.</param>
    /// <param name="flags">The authenticator data's flags.</param>
    /// <param name="challenge">The challenge signed for; the options' own unless given.</param>
    /// <param name="crossOrigin">Whether the browser says the page was in a frame of another origin.</param>
    /// <param name="userHandle">The user handle answered; the one registered with unless given.</param>
    /// <param name="noUserHandle">Whether to answer no user handle at all.</param>
    /// <param name="signedBy">Another authenticator whose key signs instead of this one's (a key the passkey is not).</param>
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

    /// <summary>The WebAuthn user handle a registration's options carry: the new account's id.</summary>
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

    /// <summary>A CBOR byte string: its head (one or two bytes of length), then the bytes.</summary>
    private static byte[] ByteString(byte[] bytes) =>
        bytes.Length < 256 ? [0x58, (byte)bytes.Length, .. bytes] : [0x59, (byte)(bytes.Length >> 8), (byte)bytes.Length, .. bytes];

    private static string Encode(byte[] bytes) => Base64Url.EncodeToString(bytes);
}
