using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

/// <summary>
/// <c>make-team</c> (#434 B9), the first of the operator's commands: a program of the sign-in
/// service's code, run as a Cloud Run job under the service's own login, so that memberships keep
/// one writer (#433, ruling 70). Started by hand (<c>infra/bootstrap/make_team.sh</c>) until the
/// master tool exists:
/// <code>signin/InfernoCloud.SignIn.dll make-team TEAM OWNER-NAME ADDRESS</code>
/// It makes the team, its owner's person and the owner's invitation in one transaction
/// (<see cref="SignInDatabase.MakeTeamAsync"/>), then hands the invitation's link on. What it
/// prints is the job's log; it never holds the owner's address. It ends with 0 when the team is
/// made, 1 when it is refused or fails, 2 when it is not given three arguments.
/// </summary>
public static class MakeTeamCommand
{
    /// <summary>The command's name, the first argument the image is started with after the program.</summary>
    public const string Name = "make-team";

    /// <summary>How long the owner's invitation can be accepted.</summary>
    public static readonly TimeSpan InvitationLifetime = TimeSpan.FromDays(7);

    /// <summary>The longest name a team or a person is given here.</summary>
    public const int NameLength = 100;

    /// <summary>The longest address there is (RFC 5321: a path of 256 octets, less its brackets).</summary>
    public const int AddressLength = 254;

    /// <summary>Runs the command.</summary>
    /// <param name="arguments">What follows the command's name: the team's name, the owner's name, the owner's address.</param>
    /// <param name="deployment">The environment the job was told it runs in, or null when it was told none.</param>
    /// <param name="open">Opens the main database as the program's login, or answers null where there is none.</param>
    /// <param name="output">Where it says what it did: the job's log.</param>
    /// <param name="clock">The time, for the invitation's end.</param>
    /// <returns>The program's exit code.</returns>
    public static async Task<int> RunAsync(
        IReadOnlyList<string> arguments,
        Deployment? deployment,
        Func<MainDatabase?> open,
        TextWriter output,
        TimeProvider clock,
        CancellationToken cancel
    )
    {
        if (arguments is not [var team, var owner, var given])
        {
            output.WriteLine($"usage: {Name} TEAM OWNER-NAME ADDRESS");
            return 2;
        }

        // TEMPORARY, until mail (#434, slice 5): the link has nowhere to go but the job's log, and
        // only staging's may hold it. Anywhere else the command does nothing at all.
        if (deployment is not { } here || !LinkMayBeWritten(here))
        {
            var where = deployment is null ? "an environment that was not named" : "production";
            output.WriteLine(
                $"{Name}: refused: mail is not built yet (#434, slice 5), and until it is the owner's invitation link "
                    + $"can be written only to a staging job's output; this is {where}. Nothing is made."
            );
            return 1;
        }

        // What is refused is said without the value: the address is never printed, and a name
        // that is refused may be one.
        if (Refusal(team, owner, given) is { } refusal)
        {
            output.WriteLine($"{Name}: refused: {refusal}. Nothing is made.");
            return 1;
        }

        await using var database = open();
        if (database is null)
        {
            output.WriteLine($"{Name}: refused: this environment has no database. Nothing is made.");
            return 1;
        }

        var token = InvitationLink.NewToken();
        var expires = clock.GetUtcNow() + InvitationLifetime;
        TeamMaking result;
        try
        {
            result = await new SignInDatabase(database).MakeTeamAsync(
                new NewTeam(team, owner, given.ToLowerInvariant(), InvitationLink.HashOf(token), expires),
                cancel
            );
        }
        catch (DatabaseException failed)
        {
            output.WriteLine($"{Name}: failed: {failed.Message}.");
            return 1;
        }

        switch (result)
        {
            case TeamMaking.Made made:
                output.WriteLine(
                    $"{Name}: made team {made.Team} (\"{team}\"), its owner's person {made.Person} (\"{owner}\") and the owner's "
                        + $"invitation {made.Invitation}, which can be accepted until {expires:yyyy-MM-dd HH:mm} UTC."
                );
                // TEMPORARY, until mail (#434, slice 5; staging only, above): the link is written to
                // the job's log, which is where the operator reads it.
                output.WriteLine(
                    $"{Name}: TEMPORARY, until mail: the owner's invitation link: {new InvitationLink(made.Team, token).At(here.SignInOrigin)}"
                );
                return 0;
            case TeamMaking.AddressHasAnAccount:
                output.WriteLine(
                    $"{Name}: refused: an account has the owner's address, and an account joins a second team only from #434's slice 6. Nothing is made."
                );
                return 1;
            case TeamMaking.AddressIsInvited:
                output.WriteLine(
                    $"{Name}: refused: a team has a pending invitation to the owner's address that has not expired. Nothing is made."
                );
                return 1;
            default:
                throw new InvalidOperationException($"{Name}: no answer for {result}.");
        }
    }

    /// <summary>
    /// Where the link may be written (TEMPORARY, until mail): a staging job's output; and in a
    /// Debug build, a run at a desk's own output, which has no log to keep it.
    /// </summary>
    private static bool LinkMayBeWritten(Deployment here)
    {
#if DEBUG
        if (here == Deployment.Local)
        {
            return true;
        }
#endif
        return here == Deployment.Staging;
    }

    /// <summary>Why the arguments are refused, or null when they are not; never a value of them.</summary>
    internal static string? Refusal(string team, string owner, string address)
    {
        if (NameRefusal(team) is { } teamRefused)
        {
            return $"the team's name {teamRefused}";
        }

        if (NameRefusal(owner) is { } ownerRefused)
        {
            return $"the owner's name {ownerRefused}";
        }

        return IsAddress(address)
            ? null
            : $"the owner's address is not one: ASCII letters, digits and marks with no space, one @, a domain with a dot, at most {AddressLength} characters";
    }

    private static string? NameRefusal(string name) =>
        name.Length == 0 || string.IsNullOrWhiteSpace(name) ? "is empty"
        : name.Length > NameLength ? $"is longer than {NameLength} characters"
        : name.Trim().Length != name.Length ? "begins or ends with a space"
        : name.Any(char.IsControl) ? "holds a control character"
        : null;

    /// <summary>
    /// A plain address: printable ASCII with no space, one <c>@</c>, a local part of 1 to 64
    /// characters, a domain of labels separated by dots, at least two of them. Lower-cased before
    /// it is stored; anything beyond ASCII is refused rather than lower-cased two ways (here and by
    /// the database's check).
    /// </summary>
    internal static bool IsAddress(string address)
    {
        if (address.Length > AddressLength || address.Any(c => c is <= ' ' or > '~'))
        {
            return false;
        }

        var at = address.IndexOf('@', StringComparison.Ordinal);
        if (at is < 1 or > 64 || address.IndexOf('@', at + 1) >= 0)
        {
            return false;
        }

        var labels = address[(at + 1)..].Split('.');
        return labels.Length >= 2 && labels.All(label => label.Length is >= 1 and <= 63);
    }
}
