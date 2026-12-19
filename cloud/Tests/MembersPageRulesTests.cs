using System.Text.RegularExpressions;
using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// The members page holds a copy of who invites whom (#433, ruling 104), to offer only the roles
/// a reader may give: its roles to give and each role's roles invited are the service's
/// (<see cref="SignInDatabase.RolesToGive"/>, <see cref="SignInDatabase.RolesInvitedBy"/>), which
/// decide.
/// </summary>
public sealed partial class MembersPageRulesTests
{
    private static readonly string Page = File.ReadAllText(Path.Combine(StatementScan.CloudFolder, "signin_web", "members.js"));

    /// <summary>The text of the page's line that begins with the text given, up to its end.</summary>
    private static string Line(string begins)
    {
        var start = Page.IndexOf(begins, StringComparison.Ordinal);
        Assert.True(start >= 0, $"members.js has no {begins}");
        return Page[(start + begins.Length)..Page.IndexOf('\n', start)];
    }

    /// <summary>The quoted words of a list, in order.</summary>
    private static string[] Words(string list) => [.. Quoted().Matches(list).Select(match => match.Groups[1].Value)];

    [GeneratedRegex("\"([a-z]+)\"")]
    private static partial Regex Quoted();

    /// <summary>One role of the page's object and what it invites: a list written out, or rolesToGive.</summary>
    [GeneratedRegex(@"(\w+): (rolesToGive|\[[^\]]*\])")]
    private static partial Regex Entry();

    [Fact]
    public void ThePagesRolesInvitedByAreTheServices()
    {
        var toGive = Words(Line("const rolesToGive = "));
        Assert.Equal(SignInDatabase.RolesToGive, toGive);

        var invitedBy = Entry()
            .Matches(Line("const rolesInvitedBy = "))
            .ToDictionary(match => match.Groups[1].Value, match => match.Groups[2].Value == "rolesToGive" ? toGive : Words(match.Groups[2].Value));
        Assert.NotEmpty(invitedBy);
        foreach (var role in new[] { "owner", "admin", "engineer", "driver", "viewer" })
        {
            // The page's invitedBy answers none for a role its object does not name.
            Assert.Equal(SignInDatabase.RolesInvitedBy(role), invitedBy.GetValueOrDefault(role, []));
        }

        Assert.Subset(new HashSet<string> { "owner", "admin", "engineer", "driver", "viewer" }, invitedBy.Keys.ToHashSet());
    }

    /// <summary>One number of the page's support rules, by its name.</summary>
    [GeneratedRegex(@"(\w+): (\d+)")]
    private static partial Regex Number();

    /// <summary>
    /// The members page's copy of what a grant of support is held to (#434 B9): a reason's least
    /// and most characters and the most hours, which the service holds and decides
    /// (<see cref="SupportGrants"/>), and the hours it offers first.
    /// </summary>
    [Fact]
    public void ThePagesSupportRulesAreTheServices()
    {
        var rules = Number().Matches(Line("const supportRules = ")).ToDictionary(match => match.Groups[1].Value, match => int.Parse(match.Groups[2].Value));
        Assert.Equal(
            new Dictionary<string, int>
            {
                ["reasonLeast"] = SupportGrants.ReasonLeast,
                ["reasonMost"] = SupportGrants.ReasonMost,
                ["hoursMost"] = SupportGrants.MostHours,
                ["hoursUsual"] = SupportGrants.UsualHours,
            },
            rules
        );
    }

    /// <summary>
    /// The page's words for a member with no sign-in to the team left name how long a sign-in is
    /// kept after it ended (#615), which the job runner deletes it by
    /// (<see cref="SystemDatabase.SignInKept"/>): a member whose sign-ins are all deleted was not
    /// active in that long, and one never signed in was not either. No word says "not yet", which
    /// would be untrue of the first.
    /// </summary>
    [Fact]
    public void ThePagesWordsForNoSignInLeftAreHowLongTheRunnerKeepsOne()
    {
        Assert.Equal($"\"Not active in the last {SystemDatabase.SignInKept}\";", Line("const notActive = "));
        Assert.Equal(2, Regex.Count(Page, @"line\(notActive\)"));
        Assert.DoesNotContain("yet active", Page, StringComparison.Ordinal);
    }
}
