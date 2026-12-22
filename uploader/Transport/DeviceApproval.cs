using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Inferno.Uploader;

public sealed record DeviceGrant([property: JsonRequired] Guid Id, [property: JsonRequired] Guid TeamId,
    [property: JsonRequired] string TeamName)
{
    internal bool Valid => Id != Guid.Empty && TeamId != Guid.Empty && !string.IsNullOrWhiteSpace(TeamName)
        && TeamName.Length <= 255 && !TeamName.Any(char.IsControl);

    public bool Matches(DeviceGrant? contacted) => contacted is not null && Id == contacted.Id && TeamId == contacted.TeamId;
}

/// <summary>Contacts the staging upload API with a locally generated device secret.</summary>
public sealed class DeviceApproval : IDisposable
{
    private const string Endpoint = "https://staging.inferno.racing/api/upload/device";
    private readonly HttpClient http;

    public DeviceApproval() : this(CreateHandler()) { }

    public DeviceApproval(HttpMessageHandler handler)
    {
        http = new HttpClient(handler) { MaxResponseContentBufferSize = 16 * 1024, Timeout = TimeSpan.FromSeconds(15) };
    }

    internal static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.None,
        ActivityHeadersPropagator = null,
    };

    public static byte[] CreateSecret() => RandomNumberGenerator.GetBytes(32);

    public static string Bearer(byte[] secret)
    {
        if (secret.Length != 32)
            throw new ArgumentException("Invalid device secret length.", nameof(secret));
        return Base64Url.EncodeToString(secret);
    }

    public static string PairingCode(byte[] secret)
    {
        if (secret.Length != 32)
            throw new ArgumentException("Invalid device secret length.", nameof(secret));
        return Base64Url.EncodeToString(SHA256.HashData(secret));
    }

    internal static bool ValidBearer(string? token)
    {
        if (token?.Length != 43 || !Base64Url.IsValid(token))
            return false;
        var bytes = Base64Url.DecodeFromChars(token);
        try
        {
            return bytes.Length == 32 && Base64Url.EncodeToString(bytes) == token;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public async Task<DeviceGrant?> ContactAsync(string token, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (!ValidBearer(token))
            throw new ArgumentException("Invalid device credential.", nameof(token));

        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = new ByteArrayContent("{}"u8.ToArray()) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(http.Timeout);
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                return null;
            if (response.StatusCode != HttpStatusCode.OK)
                throw new HttpRequestException("Device approval could not be checked.");

            await response.Content.LoadIntoBufferAsync(http.MaxResponseContentBufferSize, timeout.Token);
            var grant = JsonSerializer.Deserialize(await response.Content.ReadAsByteArrayAsync(timeout.Token), UploadJson.Default.DeviceGrant);
            return grant is { Valid: true } ? grant : throw new JsonException("Invalid device grant.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException
            || (ex is OperationCanceledException && !cancel.IsCancellationRequested))
        {
            // Never expose an echoed credential or server-provided message.
            throw new HttpRequestException("Device approval could not be checked.");
        }
    }

    public void Dispose() => http.Dispose();
}
