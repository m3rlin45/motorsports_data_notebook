using System.Text.Json;
using System.Text.Json.Serialization;
using InfernoAnalyzer.Core.Profiles;

namespace InfernoAnalyzer.App.Settings;

// New fields need defaults so older settings files still load.
public sealed class AppSettings
{
    public const int MaxRecentFiles = 10;

    public double WindowWidth { get; set; } = 1280;

    public double WindowHeight { get; set; } = 800;

    public bool Maximized { get; set; }

    public double SidebarWidth { get; set; } = 288;

    public bool SidebarCollapsed { get; set; }

    public string Theme { get; set; } = "System";

    public bool MenuInTitleBar { get; set; } = true;

    public string? LastTab { get; set; }

    public string? LastFolder { get; set; }

    public List<string> RecentFiles { get; set; } = new();

    public Dictionary<string, Dictionary<string, string>> Tabs { get; set; } = new();

    public Dictionary<string, List<string>> ChannelsByVehicle { get; set; } = new();

    public void AddRecent(string path)
    {
        RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, path);
        if (RecentFiles.Count > MaxRecentFiles)
        {
            RecentFiles.RemoveRange(MaxRecentFiles, RecentFiles.Count - MaxRecentFiles);
        }

        LastFolder = Path.GetDirectoryName(path) ?? LastFolder;
    }
}

public sealed class SettingsStore
{
    private readonly string? _path;

    public SettingsStore(string? path = null)
    {
        _path = path;
        Settings = Load();
    }

    public static string DefaultPath() =>
        Path.Combine(Path.GetDirectoryName(ProfileStore.UserProfilesPath())!, "analyzer_settings.json");

    public AppSettings Settings { get; }

    private AppSettings Load()
    {
        if (_path is null || !File.Exists(_path))
        {
            return new AppSettings();
        }

        try
        {
            using var stream = File.OpenRead(_path);
            return JsonSerializer.Deserialize(stream, SettingsJsonContext.Default.AppSettings) ?? new AppSettings();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return new AppSettings(); // an unreadable settings file must never stop the app from starting
        }
    }

    public void Save()
    {
        if (_path is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            using (var stream = File.Create(temp))
            {
                JsonSerializer.Serialize(stream, Settings, SettingsJsonContext.Default.AppSettings);
            }

            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext
{
}
