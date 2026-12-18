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
/// (<see cref="SignInDatabase.MakeTeamAsync"/>), and mails the owner the invitation
/// (<see cref="InvitationMail"/>, #434, slice 5) before that transaction commits. It needs what an
/// environment that mails has: its name and its mail key (<see cref="MailSenders.For"/>); told
/// either not, it refuses before the database is opened. What it prints is the job's log, in plain
/// lines, the last of which says how it ended (<see cref="Mailed"/> when the team is made); it
/// never holds the owner's address, the invitation's link or its token, which go in the message
/// alone. It ends with 0 when the team is made, 1 when it is refused or fails, 2 when it is not
/// given three arguments.
/// <para>
/// The invitation is mailed before the commit, not after: a send that fails rolls the team back
/// and the command can be run again, where the other order would leave a team whose owner was
/// never invited and could not be, since the database keeps only the SHA-256 of the link's token
/// and no link can be made again or sent again. What this order cannot undo is a commit that fails
/// after the send: the owner then holds a link that opens nothing, and the command says so.
/// </para>
/// </summary>
public static class MakeTeamCommand
{
    /// <summary>The command's name, the first argument the image is started with after the program.</summary>
    public const string Name = "make-team";

    /// <summary>What the last line of a run that made the team begins with, which the script waits for.</summary>
    public const string Mailed = $"{Name}: mailed the owner's invitation to the owner's address";

    /// <summary>How long the owner's invitation can be accepted.</summary>
    public static readonly TimeSpan InvitationLifetime = TimeSpan.FromDays(7);

    /// <summary>The longest name a team or a person is given here.</summary>
    public const int NameLength = 100;

    /// <summary>The longest address there is (RFC 5321: a path of 256 octets, less its brackets).</summary>
    public const int AddressLength = MailAddresses.Length;

    /// <summary>Runs the command.</summary>
    /// <param name="arguments">What follows the command's name: the team's name, the owner's name, the owner's address.</param>
    /// <param name="deployment">The environment the job was told it runs in, or null when it was told none.</param>
    /// <param name="open">Opens the main database as the program's login, or answers null where there is none.</param>
    /// <param name="mail">What mails the owner's invitation (<see cref="MailSenders.For"/>), or null where the environment keeps no mail key.</param>
    /// <param name="output">Where it says what it did: the job's log.</param>
    /// <param name="clock">The time, for the invitation's end.</param>
    /// <param name="newToken">Makes the invitation's token: <see cref="InvitationLink.NewToken"/>, or a test's.</param>
    /// <param name="cancel">Cancels the run.</param>
    /// <returns>The program's exit code.</returns>
    public static async Task<int> RunAsync(
        IReadOnlyList<string> arguments,
        Deployment? deployment,
        Func<MainDatabase?> open,
        IMailSender? mail,
        TextWriter output,
        TimeProvider clock,
        Func<byte[]> newToken,
        CancellationToken cancel
    )
    {
        if (arguments is not [var team, var owner, var given])
        {
            output.WriteLine($"usage: {Name} TEAM OWNER-NAME ADDRESS");
            return 2;
        }

        // What an environment that mails has, said before anything else: its name, then its key.
        if (deployment is not { } here)
        {
            output.WriteLine(
                $"{Name}: refused: this environment is not named ({Deployment.Variable}), so the owner's invitation cannot be mailed. Nothing is made."
            );
            return 1;
        }

        if (mail is null)
        {
            output.WriteLine(
                $"{Name}: refused: this environment keeps no mail key ({MailKeySecret.Variable}), so the owner's invitation cannot be mailed. Nothing is made."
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

        // As an account keeps it, so that a recovery finds the account by any case of it.
        var address =
            MailAddresses.AsKept(given) ?? throw new InvalidOperationException("The owner's address was not refused, but is not one an account keeps.");
        var token = newToken();
        var expires = clock.GetUtcNow() + InvitationLifetime;
        var mailed = false;
        string? id = null;
        TeamMaking result;
        try
        {
            result = await new SignInDatabase(database).MakeTeamAsync(
                new NewTeam(
                    team,
                    owner,
                    address,
                    InvitationLink.HashOf(token),
                    expires,
                    new InvitationCounts(
                        Asks.DayOf(clock.GetUtcNow()),
                        clock.GetUtcNow() - Invitations.Window,
                        MailDay.Of(here).Invitations,
                        Invitations.PerAddress
                    )
                ),
                async made =>
                {
                    // Before the commit (the class's remarks): what this throws rolls the team back.
                    var invitation = InvitationMail.Compose(here, address, team, owner, new InvitationLink(made.Team, token));
                    id = await mail.SendAsync(invitation, cancel);
                    mailed = true;
                },
                cancel
            );
        }
        catch (MailFailed failed) when (failed.MayHaveBeenSent)
        {
            output.WriteLine(
                $"{Name}: failed: whether the owner's invitation was mailed is not known ({failed.Message}). Nothing is made, and if the message arrives, its link opens nothing."
            );
            return 1;
        }
        catch (MailFailed failed)
        {
            output.WriteLine($"{Name}: failed: the owner's invitation was not mailed ({failed.Message}). Nothing is made.");
            return 1;
        }
        catch (DatabaseException failed) when (mailed)
        {
            output.WriteLine($"{Name}: failed after the owner's invitation was mailed{Of(id)}: {failed.Message}. {DeadLink}");
            return 1;
        }
        catch (DatabaseException failed)
        {
            output.WriteLine($"{Name}: failed: {failed.Message}.");
            return 1;
        }
        catch (OperationCanceledException) when (mailed)
        {
            output.WriteLine($"{Name}: cancelled after the owner's invitation was mailed{Of(id)}. {DeadLink}");
            throw;
        }

        switch (result)
        {
            case TeamMaking.Made made:
                output.WriteLine(
                    $"{Name}: made team {made.Team} (\"{team}\"), its owner's person {made.Person} (\"{owner}\") and the owner's "
                        + $"invitation {made.Invitation}, which can be accepted until {expires:yyyy-MM-dd HH:mm} UTC."
                );
                output.WriteLine(id is null ? $"{Mailed}." : $"{Mailed}; the mail service's id of the message: {id}.");
                return 0;
            case TeamMaking.AtACount { Environment: true }:
                output.WriteLine(
                    $"{Name}: refused: this environment has made {MailDay.Of(here).Invitations} invitations and break-glass notices in the UTC day, the most it mails. Nothing is made; run it again tomorrow."
                );
                return 1;
            case TeamMaking.AtACount { Environment: false }:
                output.WriteLine(
                    $"{Name}: refused: the owner's address has been sent {Invitations.PerAddress} invitations within {Invitations.Window.TotalHours} hours. Nothing is made."
                );
                return 1;
            default:
                throw new InvalidOperationException($"{Name}: no answer for {result}.");
        }
    }

    /// <summary>
    /// What follows a failure after the send: nothing is made, and the link mailed cannot be made
    /// to work or sent again, since the database keeps only its token's hash.
    /// </summary>
    private const string DeadLink =
        "Nothing is made, and the link the owner was mailed opens nothing; it cannot be sent again, since only its token's hash was kept. Run make-team again.";

    /// <summary>The mail service's id of the message, where it gave one, to find the message in its log.</summary>
    private static string Of(string? id) => id is null ? "" : $" (the mail service's id of the message: {id})";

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

        // A plain address (MailAddresses.IsPlain), which a message's header can hold as it is.
        // Lower-cased before it is stored (MailAddresses.AsKept); anything beyond ASCII is refused
        // rather than lower-cased two ways (here and by the database's check).
        return MailAddresses.AsKept(address) is not null
            ? null
            : $"the owner's address is not one that is mailed: ASCII letters, digits and . _ + - before one @, a domain of two or more labels after it, at most {AddressLength} characters";
    }

    /// <summary>
    /// A name's own limits, then what keeps it out of a message's text and what keeps it from being
    /// read as an address or a link (<see cref="MailText"/>): a name goes into an invitation as it is written, the owner's here and a member's from the
    /// members page (<see cref="MemberInvitationMail"/>).
    /// </summary>
    internal static string? NameRefusal(string name) =>
        name.Length == 0 || string.IsNullOrWhiteSpace(name) ? "is empty"
        : name.Length > NameLength ? $"is longer than {NameLength} characters"
        : name.Trim().Length != name.Length ? "begins or ends with a space"
        : name.Any(char.IsControl) ? "holds a control character"
        : MailText.Refusal(name) ?? MailText.LinkRefusal(name);
}
