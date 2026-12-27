using System.Security.Cryptography;
using System.Text.Json;

namespace Inferno.Client;

/// <summary>What a link leaves on this computer. The token and the view are credentials.</summary>
/// <param name="Team">The link's team. A file that inferno wrote before the service named it has none.</param>
/// <param name="TeamName">Its name when it was linked, to show.</param>
public sealed record Linked(string Token, string View, string Host, Guid? Team = null, string? TeamName = null);

/// <summary>Keeps the link to one host: protected by the user's data protection on Windows, elsewhere in a file only the user can read.</summary>
public sealed class TokenStore(string folder, Hosts hosts)
{
    private readonly string path = Path.Combine(folder, $"{new Uri(hosts.Web).Host}.link");

    /// <summary>inferno's folder. Another program keeps its own link in its own.</summary>
    public static string UserFolder =>
        Path.Combine(
            Environment.GetFolderPath(
                OperatingSystem.IsWindows() ? Environment.SpecialFolder.LocalApplicationData : Environment.SpecialFolder.ApplicationData,
                Environment.SpecialFolderOption.DoNotVerify),
            "inferno");

    /// <summary>The link, or null where there is none that this user can read.</summary>
    public Linked? Load()
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var kept = File.ReadAllBytes(path);
            kept = OperatingSystem.IsWindows() ? ProtectedData.Unprotect(kept, null, DataProtectionScope.CurrentUser) : kept;
            return JsonSerializer.Deserialize<Linked>(kept) is { } linked && linked.Host == hosts.Web ? linked : null;
        }
        catch (Exception failed) when (failed is CryptographicException or JsonException)
        {
            return null;
        }
    }

    public void Save(Linked linked)
    {
        var kept = JsonSerializer.SerializeToUtf8Bytes(linked);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (OperatingSystem.IsWindows())
        {
            kept = ProtectedData.Protect(kept, null, DataProtectionScope.CurrentUser);
        }
        else
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        // Always a new file, since an old one would keep its mode.
        Directory.CreateDirectory(folder);
        var made = $"{path}.{Guid.NewGuid():N}";
        using (var file = new FileStream(made, options))
        {
            file.Write(kept);
        }

        File.Move(made, path, overwrite: true);
    }

    public void Forget() => File.Delete(path);
}
