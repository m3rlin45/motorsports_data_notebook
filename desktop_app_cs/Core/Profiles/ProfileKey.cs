namespace InfernoAnalyzer.Core.Profiles;

// Lookup keys for the logger map: `"<logger id>"` or `"<logger id>/<vehicle>"` for a logger shared between cars.
public static class ProfileKey
{
    public const char Separator = '/';

    public static string Make(string loggerId, string? vehicle = null)
    {
        loggerId = loggerId.Trim();
        return string.IsNullOrEmpty(vehicle) ? loggerId : $"{loggerId}{Separator}{vehicle.Trim()}";
    }

    public static (string LoggerId, string? Vehicle) Split(string key)
    {
        var i = key.IndexOf(Separator);
        if (i < 0)
        {
            return (key, null);
        }

        var vehicle = key[(i + 1)..];
        return (key[..i], vehicle.Length == 0 ? null : vehicle);
    }
}
