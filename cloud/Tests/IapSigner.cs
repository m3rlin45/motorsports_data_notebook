using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using InfernoCloud.Master;
using InfernoCloud.Service;

namespace InfernoCloud.Tests;

// IAP as the tests play it: a P-256 key of its own, published as an IAP key under `Kid`, that signs assertions as
// IAP signs them (ES256, its issuer), for staging's master tool unless told otherwise.
internal sealed class IapSigner
{
    public const string Kid = "test-iap-key";

    public const string Operator = "operator@example.com";

    public const string Subject = "accounts.google.com:1234567890";

    public const string Pipeline = "pipeline@inferno-racing-staging.iam.gserviceaccount.com";

    public const string PipelineSubject = "accounts.google.com:100000000000000000001";

    public static IapSigner Shared { get; } = new();

    private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public IIapKeys Keys => new FixedIapKeys(new Dictionary<string, ECDsa>(StringComparer.Ordinal) { [Kid] = PublicKey(key) });

    public string Jwk(string kid = Kid)
    {
        var point = key.ExportParameters(false).Q;
        return new JsonObject
        {
            ["keys"] = new JsonArray(
                new JsonObject
                {
                    ["kty"] = "EC",
                    ["crv"] = "P-256",
                    ["alg"] = "ES256",
                    ["use"] = "sig",
                    ["kid"] = kid,
                    ["x"] = Base64Url.EncodeToString(point.X),
                    ["y"] = Base64Url.EncodeToString(point.Y),
                }
            ),
        }.ToJsonString();
    }

    /// <summary>An assertion as IAP makes one: for the person, now, for its ten minutes, unless told otherwise.</summary>
    public string Assertion(
        string? audience = null,
        string? email = Operator,
        DateTimeOffset? issued = null,
        TimeSpan? lasts = null,
        string algorithm = "ES256",
        string kid = Kid,
        string issuer = IapAssertion.Issuer,
        IapSigner? signedBy = null,
        bool derSignature = false,
        string subject = Subject
    )
    {
        var at = issued ?? DateTimeOffset.UtcNow;
        var header = new JsonObject { ["alg"] = algorithm, ["typ"] = "JWT", ["kid"] = kid };
        var payload = new JsonObject
        {
            ["iss"] = issuer,
            ["aud"] = audience ?? Deployment.Staging.MasterIapAudience,
            ["iat"] = at.ToUnixTimeSeconds(),
            ["exp"] = (at + (lasts ?? TimeSpan.FromMinutes(10))).ToUnixTimeSeconds(),
            ["sub"] = subject,
        };
        if (email is not null)
        {
            payload["email"] = email;
        }

        var signed = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(header.ToJsonString())) + "."
            + Base64Url.EncodeToString(Encoding.UTF8.GetBytes(payload.ToJsonString()));
        var signature = (signedBy ?? this).key.SignData(
            Encoding.ASCII.GetBytes(signed),
            HashAlgorithmName.SHA256,
            derSignature ? DSASignatureFormat.Rfc3279DerSequence : DSASignatureFormat.IeeeP1363FixedFieldConcatenation
        );
        return signed + "." + Base64Url.EncodeToString(signature);
    }

    private static ECDsa PublicKey(ECDsa key)
    {
        var copy = ECDsa.Create();
        copy.ImportParameters(key.ExportParameters(false));
        return copy;
    }
}

internal sealed class FixedIapKeys(IReadOnlyDictionary<string, ECDsa> keys) : IIapKeys
{
    public ValueTask<ECDsa?> KeyAsync(string kid, CancellationToken cancel) => ValueTask.FromResult(keys.TryGetValue(kid, out var key) ? key : null);
}

internal sealed class ThroughIap(IapSigner signer) : DelegatingHandler
{
    public static readonly HttpRequestOptionsKey<bool> Around = new("around IAP");

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!request.Options.TryGetValue(Around, out var around) || !around)
        {
            if (!request.Headers.Contains(IapAssertion.Header))
            {
                request.Headers.TryAddWithoutValidation(IapAssertion.Header, signer.Assertion());
            }
        }

        return base.SendAsync(request, cancellationToken);
    }
}
