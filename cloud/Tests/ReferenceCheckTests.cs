using InfernoCloud.Check;

namespace InfernoCloud.Tests;

/// <summary>
/// The reference check (#443 K10.4) on a program it must refuse: the tests themselves, which
/// look into the database with the driver and ship libraries no service has. That the programs
/// of the image pass it is held where the image is built (<c>cloud/Dockerfile</c>) and by
/// <c>just cloud-check-references</c>.
/// </summary>
public sealed class ReferenceCheckTests
{
    private static readonly string Folder = AppContext.BaseDirectory;

    /// <summary>The tests' own manifest: their folder also holds those of the programs they host.</summary>
    private static readonly string Manifest = Path.Combine(Folder, "InfernoCloud.Tests.deps.json");

    private static HashSet<string> Listed =>
        File.ReadLines(Path.Combine(Folder, "shipped.txt"))
            .Select(line => line.Split('#')[0].Trim())
            .Where(line => line.Length > 0)
            .ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void AnAssemblyOutsideTheDataLayerThatRefersToTheDriverIsRefused()
    {
        var findings = References.Check(Folder, Listed, Manifest);

        Assert.Contains("InfernoCloud.Tests refers to Npgsql", findings);
        Assert.Contains("InfernoCloud.Tests refers to System.Data.Common", findings);
    }

    [Fact]
    public void AnAssemblyThatIsNotOnTheListIsRefused()
    {
        var findings = References.Check(Folder, Listed, Manifest);

        Assert.Contains("xunit.v3.core is shipped and not on the list", findings);
        Assert.Contains("InfernoCloud.Tests is shipped and not on the list", findings);
    }

    [Fact]
    public void TheDataLayerAndTheServicesAreNotRefusedForWhatTheyReferTo()
    {
        var findings = References.Check(Folder, Listed, Manifest);

        Assert.DoesNotContain(findings, finding => finding.StartsWith("InfernoCloud.Data ", StringComparison.Ordinal));
        Assert.DoesNotContain(findings, finding => finding.StartsWith("InfernoCloud.Schema ", StringComparison.Ordinal));
        Assert.DoesNotContain(findings, finding => finding.StartsWith("InfernoCloud.Service ", StringComparison.Ordinal));
        Assert.DoesNotContain(findings, finding => finding.StartsWith("InfernoCloud.Server ", StringComparison.Ordinal));
        Assert.DoesNotContain(findings, finding => finding.StartsWith("InfernoCloud.SignIn ", StringComparison.Ordinal));
        Assert.DoesNotContain(findings, finding => finding.StartsWith("Npgsql ", StringComparison.Ordinal));
    }

    [Fact]
    public void AFolderWithSeveralManifestsIsNotAPublishedProgram()
    {
        var finding = Assert.Single(References.Check(Folder, Listed));

        Assert.EndsWith("build manifests (*.deps.json), not one", finding);
    }

    [Fact]
    public void AnAssemblyTheBuildDoesNotNameIsRefused()
    {
        var folder = Directory.CreateTempSubdirectory("reference-check").FullName;
        try
        {
            foreach (var file in Directory.GetFiles(Folder, "InfernoCloud.S*.dll").Concat(Directory.GetFiles(Folder, "InfernoCloud.Server.deps.json")))
            {
                File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
            }

            // A library dropped beside a published program, which its build knows nothing of.
            File.Copy(Path.Combine(Folder, "InfernoCloud.Check.dll"), Path.Combine(folder, "Planted.dll"));

            var findings = References.Check(folder, Listed);

            Assert.Contains("InfernoCloud.Check is shipped and the build's manifest does not name it", findings);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
