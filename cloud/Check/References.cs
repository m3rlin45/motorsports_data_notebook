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
    /// <summary>The database's driver, and the library statements are sent through.</summary>
    private static readonly string[] Driver = ["Npgsql", "Dapper"];

    /// <summary>
    /// The data layer: how a program reaches the database (<c>Data</c>), and the run's two steps
    /// on it (<c>Schema</c>). With the driver itself, the only assemblies that may refer to it.
    /// </summary>
    private static readonly string[] DataLayer = ["InfernoCloud.Data", "InfernoCloud.Schema"];

    /// <summary>The framework's calls that load code by name.</summary>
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

    /// <summary>
    /// The names of what a run at a desk has and the image must not (<c>#if DEBUG</c>): the local
    /// environment's entry in the table, its database reached with no password, the pages the
    /// two services serve themselves, and its mail, printed in place of sending it (#434, slice 5).
    /// A type, method, property or field of ours by one of them.
    /// </summary>
    /// <remarks>
    /// This list and <see cref="DeskStrings"/> are the one place the check learns them: a new name
    /// or literal that only a desk's run may hold is added here in the commit that adds it.
    /// </remarks>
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
    ];

    /// <summary>
    /// The same, as the text of a literal in our code: the environment's name, the names of its
    /// variables, its addresses (the loopback the service listens on, the desk's two origins), the
    /// name and the address its mail is printed under, and the line printed before each message.
    /// </summary>
    private static readonly string[] DeskStrings =
    [
        "local",
        "DATABASE_HOST",
        "DATABASE_PORT",
        "INFERNO_PAGES",
        "localhost",
        "http://localhost:8080",
        "http://localhost:8081",
        "Inferno Racing (desk)",
        "noreply@desk.example",
        "mail, printed at a desk in place of sending it:",
    ];

    /// <summary>How a finding of <see cref="DeskNames"/> or <see cref="DeskStrings"/> ends.</summary>
    public const string DeskOnly = "which only a Debug build may hold (a run at a desk)";

    /// <summary>Checks one program as published.</summary>
    /// <param name="folder">The folder <c>dotnet publish</c> wrote: its assemblies and its manifest.</param>
    /// <param name="listed">The committed list of assemblies that may be shipped.</param>
    /// <param name="manifest">
    /// The build's manifest of the program. Null takes the folder's one <c>*.deps.json</c>, which
    /// is what a published program has; a folder with several is refused.
    /// </param>
    /// <returns>What was found, one line each; empty when the program is clean.</returns>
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

    /// <summary>What of a run at a desk an assembly of ours holds, by name or by literal.</summary>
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

    /// <summary>
    /// What the build's manifest says of a program: which assemblies are our own projects, and
    /// the file name of every assembly it ships.
    /// </summary>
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
