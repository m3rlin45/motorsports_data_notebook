namespace InfernoAnalyzer.Core.Profiles;

// Reads the logger ID and vehicle name a session is identified by. Port of `get_logger_id` / `get_vehicle_name`;
// metadata values are the string form of what the parser reports.
public static class LogIdentity
{
    private static readonly string[] VehicleKeys = { "Vehicle", "Vehicle Name", "vehicle_name", "vehicle" };

    // The logger serial for AIM files, `"iracing"` for IBT files (all iRacing cars share channel names), else
    // null.
    public static string? GetLoggerId(IReadOnlyDictionary<string, string> metadata)
    {
        if (LoggerIdValue(metadata) is { } id)
        {
            return id;
        }

        return metadata.ContainsKey("session_info_yaml") ? "iracing" : null;
    }

    public static bool IsIracingSession(IReadOnlyDictionary<string, string> metadata) =>
        GetLoggerId(metadata) == "iracing";

    // The vehicle name: the `Vehicle` metadata when set (Race Studio writes it to .xrk files), else the vehicle
    // token of the Race Studio file name for AIM files (.xrz exports leave the field empty).
    public static string? GetVehicleName(IReadOnlyDictionary<string, string> metadata, string? fileName = null)
    {
        foreach (var key in VehicleKeys)
        {
            if (metadata.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        // Only AIM files follow the Race Studio naming scheme ("present" means
        // the same as in GetLoggerId: an empty logger ID counts as absent).
        if (LoggerIdValue(metadata) is null || string.IsNullOrEmpty(fileName))
        {
            return null;
        }

        return VehicleFromFileName(fileName);
    }

    // The vehicle token of a Race Studio 3 file name `<Racer>_<Vehicle>_<Track>_<Session>_a_<NNNN>`, or null.
    public static string? VehicleFromFileName(string fileName)
    {
        var stem = Path.GetFileName(fileName);
        var dot = stem.LastIndexOf('.');
        if (dot >= 0)
        {
            stem = stem[..dot];
        }

        var parts = stem.Split('_');
        if (parts.Length < 3)
        {
            return null;
        }

        var vehicle = parts[1].Trim();
        return vehicle.Length == 0 ? null : vehicle;
    }

    // Python: `metadata.get("Logger ID") or metadata.get("logger_id")` — empty strings fall through.
    private static string? LoggerIdValue(IReadOnlyDictionary<string, string> metadata)
    {
        foreach (var key in new[] { "Logger ID", "logger_id" })
        {
            if (metadata.TryGetValue(key, out var value) && !string.IsNullOrEmpty(value))
            {
                return value;
            }
        }

        return null;
    }
}
