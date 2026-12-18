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
        // What a run at a desk has is another clause, and the tests' builds are Debug ones (below).
        var findings = References.Check(Folder, Listed, Manifest).Where(finding => !finding.EndsWith(References.DeskOnly, StringComparison.Ordinal));

        Assert.DoesNotContain(findings, finding => finding.StartsWith("InfernoCloud.Data ", StringComparison.Ordinal));
        Assert.DoesNotContain(findings, finding => finding.StartsWith("InfernoCloud.Jobs ", StringComparison.Ordinal));
        Assert.DoesNotContain(findings, finding => finding.StartsWith("InfernoCloud.Master ", StringComparison.Ordinal));
        Assert.DoesNotContain(findings, finding => finding.StartsWith("InfernoCloud.Schema ", StringComparison.Ordinal));
        Assert.DoesNotContain(findings, finding => finding.StartsWith("InfernoCloud.Service ", StringComparison.Ordinal));
        Assert.DoesNotContain(findings, finding => finding.StartsWith("InfernoCloud.Server ", StringComparison.Ordinal));
        Assert.DoesNotContain(findings, finding => finding.StartsWith("InfernoCloud.SignIn ", StringComparison.Ordinal));
        Assert.DoesNotContain(findings, finding => finding.StartsWith("Npgsql ", StringComparison.Ordinal));
    }

    /// <summary>
    /// What the check finds of a run at a desk in the programs beside the tests, without the
    /// suffix every such finding ends with. The check's own lists and the tests' own text hold the
    /// names too; neither is shipped.
    /// </summary>
    private static IEnumerable<string> DeskFindingsOfThePrograms()
    {
        string[] programs = ["InfernoCloud.Data ", "InfernoCloud.Jobs ", "InfernoCloud.Master ", "InfernoCloud.Service ", "InfernoCloud.SignIn ", "InfernoCloud.Server ", "InfernoCloud.Schema "];
        return References
            .Check(Folder, Listed, Manifest)
            .Where(finding => finding.EndsWith(References.DeskOnly, StringComparison.Ordinal))
            .Where(finding => programs.Any(program => finding.StartsWith(program, StringComparison.Ordinal)))
            .Select(finding => finding[..^(References.DeskOnly.Length + 2)])
            .Order(StringComparer.Ordinal);
    }

#if DEBUG
    /// <summary>
    /// The programs beside the tests are Debug builds, which hold what a run at a desk has: each
    /// piece of it is found, by name and by literal. The image's programs, published in Release,
    /// hold none (the Dockerfile and <c>just cloud-check-references</c> run the check on them).
    /// </summary>
    [Fact]
    public void WhatARunAtADeskHasIsRefused() =>
        Assert.Equal(
            [
                "InfernoCloud.Data holds the literal \"DATABASE_HOST\"",
                "InfernoCloud.Data holds the literal \"DATABASE_PORT\"",
                "InfernoCloud.Data holds the name FromLocal",
                "InfernoCloud.Data holds the name FromLocalEnvironment",
                "InfernoCloud.Data holds the name HostVariable",
                "InfernoCloud.Data holds the name PortVariable",
                "InfernoCloud.Server holds the literal \"INFERNO_PAGES\"",
                "InfernoCloud.Service holds the literal \"Inferno Racing (desk)\"",
                "InfernoCloud.Service holds the literal \"http://localhost:8080\"",
                "InfernoCloud.Service holds the literal \"http://localhost:8081\"",
                "InfernoCloud.Service holds the literal \"local\"",
                "InfernoCloud.Service holds the literal \"localhost\"",
                "InfernoCloud.Service holds the literal \"noreply@desk.example\"",
                "InfernoCloud.Service holds the name Local",
                "InfernoCloud.Service holds the name LocalPages",
                "InfernoCloud.Service holds the name UseLocalPages",
                "InfernoCloud.Service holds the name get_Local",
                "InfernoCloud.SignIn holds the literal \"INFERNO_PAGES\"",
                "InfernoCloud.SignIn holds the literal \"mail, printed at a desk in place of sending it:\"",
                "InfernoCloud.SignIn holds the name DeskMail",
            ],
            DeskFindingsOfThePrograms()
        );
#else
    /// <summary>Built in Release, the programs beside the tests hold nothing of a run at a desk.</summary>
    [Fact]
    public void AReleaseBuildHoldsNothingOfARunAtADesk() => Assert.Empty(DeskFindingsOfThePrograms());
#endif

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
