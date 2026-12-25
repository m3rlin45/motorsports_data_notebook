namespace InfernoCloud.Data;

public static class OperatorActions
{
    public const string MakeTeam = "make team";

    public const string SupportPersonAdd = "support person add";

    public const string SupportPersonRemove = "support person remove";

    public const string BreakGlassOpen = "break-glass open";

    public const string BreakGlassEnd = "break-glass end";

    public const string EndAllAccess = "end all access";

    public static IReadOnlyList<string> Built { get; } = [MakeTeam, SupportPersonAdd, SupportPersonRemove, BreakGlassOpen, BreakGlassEnd, EndAllAccess];

    public static readonly TimeSpan StartWithin = TimeSpan.FromHours(1);

    public static bool HasAddress(string kind) => kind is MakeTeam or SupportPersonAdd;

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
            EndAllAccess =>
                "Sign out every member of every team, and revoke every uploader. Everyone signs in again with their passkey, and each uploader must be approved again.",
            _ => throw new InvalidOperationException($"No sentence for the kind {action.Kind}."),
        };

    public static string What(Stored action) =>
        action.Kind switch
        {
            MakeTeam => $"Make the team “{action.Name}”",
            SupportPersonAdd => $"Put “{action.Name}” on the support list",
            SupportPersonRemove => $"Take “{action.ListedName}” off the support list",
            BreakGlassOpen => $"Open {TeamOf(action)} to “{action.ListedName}” for {Hours(action.Hours)}, without its consent",
            BreakGlassEnd => $"End the break-glass of “{action.ListedName}” in {TeamOf(action)}",
            EndAllAccess => "Sign everyone out and revoke every uploader",
            _ => action.Kind,
        };

    private static string Hours(short? hours) => hours == 1 ? "1 hour" : $"{hours} hours";

    private static string TeamOf(Stored action) => action.TeamName is { } name ? $"“{name}”" : "a team gone from the registry";

    // An action as the tool reads it back to say it: its kind, its columns, its address and owner's name (null
    // once gone), the support person's name on the list and the team's in the registry (null where it names none,
    // or they are gone).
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
