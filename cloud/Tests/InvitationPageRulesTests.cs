using System.Text.RegularExpressions;
using InfernoCloud.Data;

namespace InfernoCloud.Tests;

public sealed partial class InvitationPageRulesTests
{
    private static readonly string Page = File.ReadAllText(Path.Combine(StatementScan.CloudFolder, "signin_web", "invitation.js"));

    private static string[] Codes(string begins)
    {
        var start = Page.IndexOf(begins, StringComparison.Ordinal);
        Assert.True(start >= 0, $"invitation.js has no {begins}");
        var end = Page.IndexOf("]", start, StringComparison.Ordinal);
        return [.. Quoted().Matches(Page[start..end]).Select(match => match.Groups[1].Value)];
    }

    [GeneratedRegex("\"([A-Z]{2})\"")]
    private static partial Regex Quoted();

    [Fact]
    public void ThePagesCountriesAreTheServices()
    {
        var listed = Codes("const countries = [");
        Assert.Equal(listed.Length, listed.Distinct().Count());
        Assert.Equal(Countries.Assigned.Order(StringComparer.Ordinal), listed.Order(StringComparer.Ordinal));

        var notOffered = Codes("const notOffered = new Set([");
        Assert.Equal(notOffered.Length, notOffered.Distinct().Count());
        Assert.Equal(Countries.NotOffered.Keys.Order(StringComparer.Ordinal), notOffered.Order(StringComparer.Ordinal));
        Assert.Subset(Countries.Assigned.ToHashSet(), Countries.NotOffered.Keys.ToHashSet());
    }
}
