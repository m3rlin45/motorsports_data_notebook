using System.Reflection;

namespace InfernoAnalyzer.Core.Profiles;

// Resolves vehicle profiles for a session: user profiles (the same `profiles.yaml` the Python package writes) over
// the builtin ones embedded from `builtin_profiles.yaml`. Port of `get_profile_for_logger` / `get_profile_for_log`
// and friends.
public sealed class ProfileStore
{
    private readonly Func<string?> _readUserYaml;
    private readonly Action<string> _writeUserYaml;
    private readonly Lazy<ProfilesYaml.Parsed> _builtin;

    public ProfileStore()
        : this(UserProfilesPath())
    {
    }

    public ProfileStore(string userProfilesPath)
        : this(
            () => File.Exists(userProfilesPath) ? File.ReadAllText(userProfilesPath) : null,
            text =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(userProfilesPath)!);
                File.WriteAllText(userProfilesPath, text);
            })
    {
        UserProfilesFile = userProfilesPath;
    }

    private ProfileStore(Func<string?> readUserYaml, Action<string> writeUserYaml)
    {
        _readUserYaml = readUserYaml;
        _writeUserYaml = writeUserYaml;
        _builtin = new Lazy<ProfilesYaml.Parsed>(() => ProfilesYaml.Parse(BuiltinYaml()));
    }

    public string? UserProfilesFile { get; }

    public static string UserProfilesPath()
    {
        string baseDir;
        if (OperatingSystem.IsWindows())
        {
            baseDir = Environment.GetEnvironmentVariable("APPDATA")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "Roaming");
        }
        else
        {
            baseDir = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        }

        return Path.Combine(baseDir, "motorsports_data_notebook", "profiles.yaml");
    }

    public static string BuiltinYaml()
    {
        using var stream = typeof(ProfileStore).Assembly.GetManifestResourceStream("builtin_profiles.yaml")
            ?? throw new InvalidOperationException("builtin_profiles.yaml is not embedded");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public IReadOnlyDictionary<string, VehicleProfile> BuiltinProfiles => _builtin.Value.Resolved;

    public IReadOnlyDictionary<string, VehicleProfile> LoadUserProfiles() => ParseUser().Resolved;

    public IReadOnlyDictionary<string, VehicleProfile> LoadProfileDefinitions()
    {
        var definitions = new Dictionary<string, VehicleProfile>(_builtin.Value.Definitions, StringComparer.Ordinal);
        foreach (var (id, profile) in ParseUser().Definitions)
        {
            definitions[id] = profile;
        }

        return definitions;
    }

    public void SaveUserProfiles(IReadOnlyDictionary<string, VehicleProfile> profiles) =>
        _writeUserYaml(ProfilesYaml.Write(profiles));

    public void SaveProfileForLogger(string loggerId, VehicleProfile profile, string? vehicle = null)
    {
        var profiles = new Dictionary<string, VehicleProfile>(LoadUserProfiles(), StringComparer.Ordinal)
        {
            [ProfileKey.Make(loggerId, vehicle)] = profile,
        };
        SaveUserProfiles(profiles);
    }

    public VehicleProfile? GetProfileForLogger(string loggerId, string? vehicle = null)
    {
        var sources = new[] { LoadUserProfiles(), BuiltinProfiles };

        if (!string.IsNullOrEmpty(vehicle))
        {
            var wanted = ProfileKey.Make(loggerId, vehicle);
            foreach (var source in sources)
            {
                foreach (var (key, profile) in source)
                {
                    if (string.Equals(key, wanted, StringComparison.OrdinalIgnoreCase))
                    {
                        return profile;
                    }
                }
            }
        }

        foreach (var source in sources)
        {
            if (source.TryGetValue(loggerId, out var profile))
            {
                return profile;
            }
        }

        return null;
    }

    public VehicleProfile? GetProfileForLog(IReadOnlyDictionary<string, string> metadata, string? fileName = null)
    {
        var loggerId = LogIdentity.GetLoggerId(metadata);
        return string.IsNullOrEmpty(loggerId)
            ? null
            : GetProfileForLogger(loggerId, LogIdentity.GetVehicleName(metadata, fileName));
    }

    private ProfilesYaml.Parsed ParseUser()
    {
        try
        {
            var text = _readUserYaml();
            return text is null ? ProfilesYaml.Parsed.Empty : ProfilesYaml.Parse(text);
        }
        catch (Exception)
        {
            return ProfilesYaml.Parsed.Empty;
        }
    }
}
