using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;

namespace InfernoCloud.Check;

/// <summary>
/// The reference check (#443 K10.4; #433, ruling 74): reads what each shipped assembly refers to,
/// so that no code but the data layer can send the database a statement. It reads the programs as
/// published, which is what the image holds.
/// <list type="bullet">
/// <item>Only the data layer refers to the database's driver.</item>
/// <item>
/// No assembly of ours outside it refers to the framework's own database types, through which a
/// host's services could hand it a connection.
/// </item>
/// <item>No assembly of ours calls what loads code by name, which is the way round a reference.</item>
/// <item>Every shipped assembly is named by the build's own manifest and is on a committed list.</item>
/// <item>
/// No assembly of ours holds what a run at a desk has (#434, slice 4), which is compiled into a
/// Debug build only: the image is published in Release.
/// </item>
/// </list>
/// Which assemblies are ours is read from the build's manifest, never typed in: given two by
/// name, the review's check missed a third library that held a statement of its own.
/// What it does not prove: reflection by a route not on its list.
/// </summary>
public static class References
{
    private static readonly string[] Driver = ["Npgsql", "Dapper"];

    private static readonly string[] DataLayer = ["InfernoCloud.Data", "InfernoCloud.Schema"];

    private static readonly string[] ByName =
    [
        "System.Reflection.Assembly.Load",
        "System.Reflection.Assembly.LoadFrom",
        "System.Reflection.Assembly.LoadFile",
        "System.Type.GetType",
        "System.Activator.CreateInstance",
        "System.Runtime.Loader.AssemblyLoadContext.LoadFromAssemblyName",
        "System.Runtime.Loader.AssemblyLoadContext.LoadFromAssemblyPath",
    ];

    private static readonly string[] DeskNames =
    [
        "Local",
        "get_Local",
        "FromLocal",
        "FromLocalEnvironment",
        "HostVariable",
        "PortVariable",
        "LocalPages",
        "UseLocalPages",
        "DeskMail",
        "LocalStorage",
        "ValidateLocalSession",
    ];

    private static readonly string[] DeskStrings =
    [
        "local",
        "DATABASE_HOST",
        "DATABASE_PORT",
        "INFERNO_PAGES",
        "localhost",
        "http://localhost:8080",
        "http://localhost:8081",
        "http://127.0.0.1:18736",
        "/local-storage",
        "Inferno Racing (desk)",
        "noreply@desk.example",
        "mail, printed at a desk in place of sending it:",
    ];

    public const string DeskOnly = "which only a Debug build may hold (a run at a desk)";

    public static List<string> Check(string folder, IReadOnlySet<string> listed, string? manifest = null)
    {
        var findings = new List<string>();
        if (manifest is null)
        {
            var manifests = Directory.GetFiles(folder, "*.deps.json");
            if (manifests.Length != 1)
            {
                return [$"{folder} holds {manifests.Length} build manifests (*.deps.json), not one"];
            }

            manifest = manifests[0];
        }

        var (ours, named) = Manifest(manifest);
        foreach (var file in Directory.GetFiles(folder, "*.dll").Order(StringComparer.Ordinal))
        {
            using var image = new PEReader(File.OpenRead(file));
            if (!image.HasMetadata)
            {
                continue;
            }

            var metadata = image.GetMetadataReader();
            var name = metadata.GetString(metadata.GetAssemblyDefinition().Name);
            var references = metadata
                .AssemblyReferences.Select(handle => metadata.GetString(metadata.GetAssemblyReference(handle).Name))
                .ToList();

            if (!named.Contains(Path.GetFileName(file)))
            {
                findings.Add($"{name} is shipped and the build's manifest does not name it");
            }

            if (!listed.Contains(name))
            {
                findings.Add($"{name} is shipped and not on the list");
            }

            if (references.Intersect(Driver).ToList() is { Count: > 0 } reached && !DataLayer.Contains(name) && !Driver.Contains(name))
            {
                findings.Add($"{name} refers to {string.Join(", ", reached)}");
            }

            if (!ours.Contains(name))
            {
                continue;
            }

            if (!DataLayer.Contains(name) && references.Contains("System.Data.Common"))
            {
                findings.Add($"{name} refers to System.Data.Common");
            }

            foreach (var handle in metadata.MemberReferences)
            {
                var member = metadata.GetMemberReference(handle);
                if (member.Parent.Kind != HandleKind.TypeReference)
                {
                    continue;
                }

                var type = metadata.GetTypeReference((TypeReferenceHandle)member.Parent);
                var called = $"{metadata.GetString(type.Namespace)}.{metadata.GetString(type.Name)}.{metadata.GetString(member.Name)}";
                if (ByName.Contains(called))
                {
                    findings.Add($"{name} calls {called}");
                }
            }

            findings.AddRange(DeskFindings(name, metadata));
        }

        return findings;
    }

    private static IEnumerable<string> DeskFindings(string name, MetadataReader metadata)
    {
        var names = metadata
            .TypeDefinitions.Select(handle => metadata.GetString(metadata.GetTypeDefinition(handle).Name))
            .Concat(metadata.MethodDefinitions.Select(handle => metadata.GetString(metadata.GetMethodDefinition(handle).Name)))
            .Concat(metadata.PropertyDefinitions.Select(handle => metadata.GetString(metadata.GetPropertyDefinition(handle).Name)))
            .Concat(metadata.FieldDefinitions.Select(handle => metadata.GetString(metadata.GetFieldDefinition(handle).Name)));
        foreach (var held in names.Where(DeskNames.Contains).Distinct().Order(StringComparer.Ordinal))
        {
            yield return $"{name} holds the name {held}, {DeskOnly}";
        }

        var literals = new HashSet<string>(StringComparer.Ordinal);
        if (metadata.GetHeapSize(HeapIndex.UserString) > 1)
        {
            for (var handle = MetadataTokens.UserStringHandle(1); !handle.IsNil; handle = metadata.GetNextHandle(handle))
            {
                literals.Add(metadata.GetUserString(handle));
            }
        }

        foreach (var held in DeskStrings.Where(literals.Contains))
        {
            yield return $"{name} holds the literal \"{held}\", {DeskOnly}";
        }
    }

    private static (HashSet<string> Ours, HashSet<string> Named) Manifest(string path)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(path));
        var ours = new HashSet<string>(StringComparer.Ordinal);
        foreach (var library in manifest.RootElement.GetProperty("libraries").EnumerateObject())
        {
            if (library.Value.GetProperty("type").GetString() == "project")
            {
                ours.Add(library.Name[..library.Name.IndexOf('/')]);
            }
        }

        var named = new HashSet<string>(StringComparer.Ordinal);
        foreach (var target in manifest.RootElement.GetProperty("targets").EnumerateObject())
        {
            foreach (var library in target.Value.EnumerateObject())
            {
                if (library.Value.TryGetProperty("runtime", out var runtime))
                {
                    foreach (var file in runtime.EnumerateObject())
                    {
                        named.Add(Path.GetFileName(file.Name));
                    }
                }
            }
        }

        return (ours, named);
    }
}
