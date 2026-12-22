using System.Security.Cryptography;
using System.Text;

namespace Inferno.Uploader;

internal sealed class DeviceLink : IDisposable
{
    private readonly string token;
    public DeviceGrant Grant { get; }
    public DeviceSender Sender { get; }

    public DeviceLink(DeviceGrant grant, byte[] secret)
    {
        token = DeviceApproval.Bearer(secret);
        Grant = grant;
        Sender = new DeviceSender(token, grant);
    }

    public Task<DeviceGrant?> ContactAsync(DeviceApproval approval, CancellationToken cancel) => approval.ContactAsync(token, cancel);

    public void Dispose() => Sender.Dispose();
}

/// <summary>One approved device binding, encrypted for the current Windows user.</summary>
internal sealed class DeviceStore(string dataPath)
{
    private const int HeaderLength = 65;
    private readonly string path = Path.Combine(dataPath, "device.dat");

    public bool Exists => File.Exists(path);

    public string QueuePath(DeviceGrant grant) => Path.Combine(dataPath, grant.TeamId.ToString("N"), grant.Id.ToString("N"), "queue.json");

    public string? FindPreviousQueue(DeviceGrant grant)
    {
        string teamPath = Path.Combine(dataPath, grant.TeamId.ToString("N"));
        if (!Directory.Exists(teamPath))
            return null;
        return new DirectoryInfo(teamPath).EnumerateDirectories()
            .Where(dir => Guid.TryParseExact(dir.Name, "N", out var id) && id != grant.Id)
            .Select(dir => new FileInfo(Path.Combine(dir.FullName, "queue.json")))
            .Where(file => file.Exists)
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .Select(file => file.FullName)
            .FirstOrDefault();
    }

    public DeviceLink? Load()
    {
        if (!Exists)
            return null;
        if (new FileInfo(path).Length > 16 * 1024)
            throw new InvalidDataException("Invalid device binding.");

        var plain = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        try
        {
            if (plain.Length <= HeaderLength || plain[0] != 1)
                throw new InvalidDataException("Invalid device binding.");
            var grant = new DeviceGrant(new Guid(plain.AsSpan(1, 16)), new Guid(plain.AsSpan(17, 16)),
                Encoding.UTF8.GetString(plain.AsSpan(HeaderLength)));
            var secret = plain.AsSpan(33, 32).ToArray();
            try
            {
                return new DeviceLink(grant, secret);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(secret);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public void Save(DeviceGrant grant, byte[] secret)
    {
        if (secret.Length != 32)
            throw new ArgumentException("Invalid device secret.", nameof(secret));

        var plain = new byte[HeaderLength + Encoding.UTF8.GetByteCount(grant.TeamName)];
        plain[0] = 1;
        grant.Id.TryWriteBytes(plain.AsSpan(1, 16));
        grant.TeamId.TryWriteBytes(plain.AsSpan(17, 16));
        secret.CopyTo(plain, 33);
        Encoding.UTF8.GetBytes(grant.TeamName, plain.AsSpan(HeaderLength));
        byte[] protectedBinding;
        try
        {
            protectedBinding = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }

        // Never overwrite an existing approval or write its plaintext to disk, even during a crash.
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                file.Write(protectedBinding);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, path);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    public void Forget() => File.Delete(path);
}
