using System.Reflection;

namespace InfernoCloud.Service;

/// <summary>What the running image was built from.</summary>
public static class BuildInfo
{
    /// <summary>The commit given to the build, or "dev" for a build that was given none.</summary>
    public static string Commit { get; } =
        typeof(BuildInfo)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .First(attribute => attribute.Key == "Commit")
            .Value!;
}
