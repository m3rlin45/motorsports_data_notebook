using System.Text.RegularExpressions;
using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// The invitation's page holds a copy of who may join (#434 B7), to say which rule before a
/// passkey is made: its ages, its codes of ISO 3166-1 and those where the service is not offered
/// are the service's (<see cref="Ages"/>, <see cref="Countries"/>), which decide.
/// </summary>
public sealed partial class InvitationPageRulesTests
{
    private static readonly string Page = File.ReadAllText(Path.Combine(StatementScan.CloudFolder, "signin_web", "invitation.js"));

    /// <summary>The quoted codes of the page's list that begins with the text given.</summary>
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

    [Fact]
    public void ThePagesAgesAreTheServices()
    {
        Assert.Contains(
            $"const ages = {{ account: {Ages.Account}, withoutConsent: {Ages.WithoutConsent}, owner: {Ages.Owner} }};",
            Page,
            StringComparison.Ordinal
        );
    }

    /// <summary>
    /// The service's day of an age, as the page works it out (<c>bornBy</c>): the same day of the
    /// month, the 28th of February for the 29th in a year with none.
    /// </summary>
    [Theory]
    [InlineData("2026-07-01", 13, "2013-07-01")]
    [InlineData("2025-02-28", 13, "2012-02-28")]
    [InlineData("2028-02-29", 13, "2015-02-28")]
    [InlineData("2024-02-29", 16, "2008-02-29")]
    [InlineData("2026-03-01", 18, "2008-03-01")]
    public void AnAgesDayIsTheSameDayOfTheMonth(string today, int years, string bornBy) =>
        Assert.Equal(DateOnly.Parse(bornBy, System.Globalization.CultureInfo.InvariantCulture), Ages.BornBy(DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture), years));
}
