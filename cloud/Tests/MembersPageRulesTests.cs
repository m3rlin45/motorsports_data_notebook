using System.Text.RegularExpressions;
using InfernoCloud.Data;

namespace InfernoCloud.Tests;

public sealed partial class MembersPageRulesTests
{
    private static readonly string Page = File.ReadAllText(Path.Combine(StatementScan.CloudFolder, "signin_web", "members.js"));

    private static string Line(string begins)
    {
        var start = Page.IndexOf(begins, StringComparison.Ordinal);
        Assert.True(start >= 0, $"members.js has no {begins}");
        return Page[(start + begins.Length)..Page.IndexOf('\n', start)];
    }

    private static string[] Words(string list) => [.. Quoted().Matches(list).Select(match => match.Groups[1].Value)];

    [GeneratedRegex("\"([a-z]+)\"")]
    private static partial Regex Quoted();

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
            Assert.Equal(SignInDatabase.RolesInvitedBy(role), invitedBy.GetValueOrDefault(role, []));
        }

        Assert.Subset(new HashSet<string> { "owner", "admin", "engineer", "driver", "viewer" }, invitedBy.Keys.ToHashSet());
    }

    [GeneratedRegex(@"(\w+): (\d+)")]
    private static partial Regex Number();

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
}
