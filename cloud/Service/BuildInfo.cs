using System.Reflection;

namespace InfernoCloud.Service;

public static class BuildInfo
{
    public static string Commit { get; } =
        typeof(BuildInfo)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .First(attribute => attribute.Key == "Commit")
            .Value!;
}
