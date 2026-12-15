using System.Text.Json;
using System.Text.Json.Serialization;
using TirePressureCalculator.Services.Modeling;

namespace TirePressureCalculator;

public class CornerSettings
{
    public double CurrentTemp { get; set; } = 20.0;
    public double TargetHotTemp { get; set; } = 80.0;
    public double TargetHotPressure { get; set; } = 1.80;
}

// Platform-pluggable persistence: Desktop/Android use the on-disk default.
// (The standalone web app at ../web mirrors this JSON shape in localStorage.)
public interface ISettingsStorage
{
    string? Read();
    void Write(string contents);
}

public enum AppMode
{
    Manual = 0,
    CircuitPrediction = 1,
}

public class PredictionSettings
{
    public string? Track { get; set; }
    public string? Car { get; set; }
    /// <summary>"dry" or "wet" (<see cref="TireModel.TrackConditions"/>).</summary>
    public string Condition { get; set; } = "dry";
    public int LapWithinStint { get; set; } = 5;
    public double AmbientTempC { get; set; } = 20.0;
    public double? TrackTempC { get; set; }
    public double? CloudCoverPct { get; set; }
    public double? TargetLapTimeS { get; set; }
    /// <summary>Selected tire compound — one tire on all four corners.</summary>
    public string? Compound { get; set; }
}

/// <summary>A corner card's targets as remembered for one configuration.</summary>
public class CornerTargets
{
    public double TargetHotTemp { get; set; }
    public double TargetHotPressure { get; set; }
}

public class AppSettings
{
    public CornerSettings FrontLeft { get; set; } = new();
    public CornerSettings FrontRight { get; set; } = new();
    public CornerSettings RearLeft { get; set; } = new();
    public CornerSettings RearRight { get; set; } = new();
    public double TempAdjustPercent { get; set; }
    /// <summary>Circuit Prediction by default; the view model drops to
    /// Manual when no model is available.</summary>
    public AppMode Mode { get; set; } = AppMode.CircuitPrediction;
    public PredictionSettings Prediction { get; set; } = new();
    /// <summary>UI language preference: "auto", "en", or "ja".</summary>
    public string UiLanguage { get; set; } = "auto";

    /// <summary>Corner targets remembered per configuration
    /// ("car|compound|condition" -> corner id "fl".."rr" -> targets). A
    /// configuration is prefilled from the model / team table the first
    /// time it is opened and after Reset; otherwise the targets the user
    /// left for it come back. Same shape as the web app's TargetMemory.</summary>
    public Dictionary<string, Dictionary<string, CornerTargets>> TargetMemory { get; set; } = new();

    /// <summary>True when these settings came from storage (vs factory
    /// defaults). First run prefills the corner targets from the model; a
    /// returning user's tuned values are left alone until they change the
    /// selection or hit Reset.</summary>
    [JsonIgnore]
    public bool LoadedFromStorage { get; set; }

    public static ISettingsStorage Storage { get; set; } = new FileSettingsStorage();

    public static AppSettings Load()
    {
        try
        {
            var json = Storage.Read();
            if (!string.IsNullOrEmpty(json))
            {
                var loaded = JsonSerializer.Deserialize(json, SettingsContext.Default.AppSettings);
                if (loaded is not null)
                {
                    loaded.Migrate();
                    loaded.LoadedFromStorage = true;
                    return loaded;
                }
            }
        }
        catch { }
        return new();
    }

    /// <summary>Brings settings saved by an older build up to this one.
    /// The track condition is dry or wet since 2026-12-12: a saved "damp"
    /// (or anything else that is not a track state) loads as "dry", and the
    /// targets remembered under such a condition are dropped, since that
    /// configuration can never be opened again. Mirrors the web app's
    /// <c>migrateSettings</c> (web/js/settings.js).</summary>
    internal void Migrate()
    {
        Prediction ??= new();
        var condition = Prediction.Condition?.ToLowerInvariant();
        Prediction.Condition = TireModel.IsTrackCondition(condition) ? condition! : "dry";
        TargetMemory ??= new();
        // Keys are "car|compound|condition".
        foreach (var key in TargetMemory.Keys
                     .Where(k => !TireModel.IsTrackCondition(k[(k.LastIndexOf('|') + 1)..]))
                     .ToList())
        {
            TargetMemory.Remove(key);
        }
    }

    public void Save()
    {
        try
        {
            var json = JsonSerializer.Serialize(this, SettingsContext.Default.AppSettings);
            Storage.Write(json);
        }
        catch { }
    }
}

public class FileSettingsStorage : ISettingsStorage
{
    private static string FilePath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TirePressureCalculator",
            "settings.json");

    public string? Read() => File.Exists(FilePath) ? File.ReadAllText(FilePath) : null;

    public void Write(string contents)
    {
        var dir = Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(dir);
        File.WriteAllText(FilePath, contents);
    }
}

// AOT-compatible JSON serialization
[JsonSerializable(typeof(AppSettings))]
[JsonSourceGenerationOptions(WriteIndented = true)]
internal partial class SettingsContext : JsonSerializerContext { }
