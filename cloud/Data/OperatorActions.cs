namespace InfernoCloud.Data;

/// <summary>
/// The operator's actions (#434 B9; slice 8, part C; 0012): their kinds, how long each wait lasts,
/// and what the master tool says of each. The master tool writes an action and its approval
/// (<see cref="MasterDatabase.AskActionAsync"/>); the sign-in service's command operator-action
/// takes it and does it (<see cref="SignInDatabase.TakeActionAsync"/>). A kind is one step of the
/// sign-in service's, with its typed columns: the command does that step and no other, so the tool
/// can make the command do exactly these, never a step of its own choosing.
/// </summary>
public static class OperatorActions
{
    /// <summary>A team made, its owner invited: make-team's step.</summary>
    public const string MakeTeam = "make team";

    /// <summary>An account put on the support list: support-person add's step.</summary>
    public const string SupportPersonAdd = "support person add";

    /// <summary>A person taken off the support list, and out of every team: support-person remove's step.</summary>
    public const string SupportPersonRemove = "support person remove";

    /// <summary>A break-glass opened: a kind the table has room for, which the tool does not yet ask (it waits for the break-glass's command).</summary>
    public const string BreakGlassOpen = "break-glass open";

    /// <summary>A break-glass ended: as <see cref="BreakGlassOpen"/>.</summary>
    public const string BreakGlassEnd = "break-glass end";

    /// <summary>The kinds the tool asks for and the command does now.</summary>
    public static IReadOnlyList<string> Built { get; } = [MakeTeam, SupportPersonAdd, SupportPersonRemove];

    /// <summary>
    /// How long an approved action waits for the command: one not started within it is ended
    /// unstarted, so that an approval is never done long after the operator gave it.
    /// </summary>
    public static readonly TimeSpan StartWithin = TimeSpan.FromHours(1);

    /// <summary>Whether a kind is for an address (its row in operator_action_address).</summary>
    public static bool HasAddress(string kind) => kind is MakeTeam or SupportPersonAdd;

    /// <summary>
    /// The sentence the operator approves with a touch, made from the action's stored row, its
    /// address's and the support list's name, and from nothing the page sent: what the touch
    /// approves is what the command will read.
    /// </summary>
    public static string Sentence(string kind, string? name, string? ownerName, string? email, string? listedName) =>
        kind switch
        {
            MakeTeam => $"Make the team “{name}”, and mail its owner, {ownerName}, an invitation at {email}.",
            SupportPersonAdd =>
                $"Put the account of {email} on the support list as “{name}”: a team's owner or admin may then let them see that team for up to 72 hours.",
            SupportPersonRemove => $"Take “{listedName}” off the support list, and end at once every team's support membership of theirs.",
            _ => throw new InvalidOperationException($"No sentence for the kind {kind}."),
        };

    /// <summary>What an action was for, as the tool's record shows it after: never an address.</summary>
    public static string What(string kind, string? name, string? listedName) =>
        kind switch
        {
            MakeTeam => $"Make the team “{name}”",
            SupportPersonAdd => $"Put “{name}” on the support list",
            SupportPersonRemove => $"Take “{listedName}” off the support list",
            _ => kind,
        };
}
