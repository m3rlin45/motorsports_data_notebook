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

    /// <summary>A break-glass opened: a person of the support list let into a team without its consent, its owner and admins mailed (break-glass open's step).</summary>
    public const string BreakGlassOpen = "break-glass open";

    /// <summary>A break-glass ended, with every way in it gave (break-glass end's step).</summary>
    public const string BreakGlassEnd = "break-glass end";

    /// <summary>The kinds the tool asks for and the command does now: every kind of the table's (0012).</summary>
    public static IReadOnlyList<string> Built { get; } = [MakeTeam, SupportPersonAdd, SupportPersonRemove, BreakGlassOpen, BreakGlassEnd];

    /// <summary>
    /// How long an approved action waits for the command: one not started within it is ended
    /// unstarted, so that an approval is never done long after the operator gave it.
    /// </summary>
    public static readonly TimeSpan StartWithin = TimeSpan.FromHours(1);

    /// <summary>Whether a kind is for an address (its row in operator_action_address).</summary>
    public static bool HasAddress(string kind) => kind is MakeTeam or SupportPersonAdd;

    /// <summary>
    /// The sentence the operator approves with a touch, made from the action's stored row, its
    /// address's, the support list's and the registry's names, and from nothing the page sent: what
    /// the touch approves is what the command will read. A break-glass's says the whole reason, which
    /// the team's owner and admins are mailed, and the team's and the person's ids beside their
    /// names, which nothing holds unique.
    /// </summary>
    public static string Sentence(Stored action) =>
        action.Kind switch
        {
            MakeTeam => $"Make the team “{action.Name}”, and mail its owner, {action.OwnerName}, an invitation at {action.Email}.",
            SupportPersonAdd =>
                $"Put the account of {action.Email} on the support list as “{action.Name}”: a team's owner or admin may then let them see that team for up to 72 hours.",
            SupportPersonRemove => $"Take “{action.ListedName}” off the support list, and end at once every team's support membership of theirs.",
            BreakGlassOpen =>
                $"Open the team “{action.TeamName}” ({action.TeamId:D}) to “{action.ListedName}” of the support list ({action.SupportPersonId:D}), as a viewer, "
                    + $"for {Hours(action.Hours)}, without the team's consent, ending first every sign-in, pass and code of theirs there and taking the place of an ended "
                    + $"support membership of theirs; its owner and admins are mailed that it is open, until when, and why: “{action.Reason}”.",
            BreakGlassEnd =>
                $"End the break-glass of “{action.ListedName}” of the support list ({action.SupportPersonId:D}) in the team “{action.TeamName}” ({action.TeamId:D}) now, "
                    + "with every sign-in, pass and code of theirs there.",
            _ => throw new InvalidOperationException($"No sentence for the kind {action.Kind}."),
        };

    /// <summary>What an action was for, as the tool's record shows it after: never an address, nor a break-glass's reason.</summary>
    public static string What(Stored action) =>
        action.Kind switch
        {
            MakeTeam => $"Make the team “{action.Name}”",
            SupportPersonAdd => $"Put “{action.Name}” on the support list",
            SupportPersonRemove => $"Take “{action.ListedName}” off the support list",
            BreakGlassOpen => $"Open {TeamOf(action)} to “{action.ListedName}” for {Hours(action.Hours)}, without its consent",
            BreakGlassEnd => $"End the break-glass of “{action.ListedName}” in {TeamOf(action)}",
            _ => action.Kind,
        };

    /// <summary>A break-glass's length, said.</summary>
    private static string Hours(short? hours) => hours == 1 ? "1 hour" : $"{hours} hours";

    /// <summary>The team an action names, as the record says it: by its name, or as gone where the registry no longer has it.</summary>
    private static string TeamOf(Stored action) => action.TeamName is { } name ? $"“{name}”" : "a team gone from the registry";

    /// <summary>
    /// An action as the tool reads it back to say it: its kind, its columns, its address and owner's
    /// name (null once gone), the support person's name on the list and the team's in the registry
    /// (null where it names none, or they are gone).
    /// </summary>
    public sealed record Stored(
        string Kind,
        string? Name,
        string? OwnerName,
        string? Email,
        Guid? SupportPersonId,
        string? ListedName,
        Guid? TeamId,
        string? TeamName,
        short? Hours,
        string? Reason
    );
}
