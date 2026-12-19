using System.Text.RegularExpressions;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

/// <summary>
/// The operator's commands the deploy hands out are the sign-in program's: every job that
/// <c>command_of</c> in <c>cloud/deploy/steps/lib.sh</c> starts as the sign-in program with a
/// command is dispatched by <see cref="SignInService.Main"/>, and a word it holds no command for is
/// refused at once rather than served as the service, so that a command left out fails here in
/// moments instead of starting a web server that never ends.
/// </summary>
public sealed class SignInCommandsTests
{
    /// <summary>The names <c>command_of</c> starts as the sign-in program with a command after it.</summary>
    private static List<string> HandedOut() =>
        Regex
            .Matches(
                File.ReadAllText(Path.Combine(StatementScan.CloudFolder, "deploy", "steps", "lib.sh")),
                """^\s*([a-z][a-z-]*)\) echo "signin/InfernoCloud\.SignIn\.dll,([a-z-]+)" ;;$""",
                RegexOptions.Multiline
            )
            .Select(match =>
            {
                // The job and its command have one name.
                Assert.Equal(match.Groups[1].Value, match.Groups[2].Value);
                return match.Groups[2].Value;
            })
            .ToList();

    /// <summary>
    /// Each command lib.sh hands out is the program's: started with its name alone, it answers as
    /// that command does (its usage, or operator-action's refusal with no operator's log named),
    /// never that it has no such command, and never serves.
    /// </summary>
    [Fact]
    public void EveryCommandTheDeployHandsOutIsDispatched()
    {
        var names = HandedOut();
        Assert.Equal(["make-team", "support-person", "operator-action", "break-glass", "delete-team", "prove-mail"], names);
        Assert.All(names, name => Assert.NotEqual((name, SignInService.NoSuchCommand), (name, SignInService.Main([name]))));
    }

    /// <summary>A word that names no command is refused at once, as the job of a command left out would be.</summary>
    [Fact]
    public void AWordThatNamesNoCommandIsRefusedNotServed()
    {
        Assert.Equal(SignInService.NoSuchCommand, SignInService.Main(["mark-team"]));
        Assert.Equal(SignInService.NoSuchCommand, SignInService.Main(["delete-teams", "mark"]));
    }
}
