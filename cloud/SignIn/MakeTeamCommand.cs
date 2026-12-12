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
/// (<see cref="SignInDatabase.MakeTeamAsync"/>), and where it mails (#434, slice 5; switched by
/// <see cref="Mails"/>, TEMPORARY) mails the owner the invitation (<see cref="InvitationMail"/>)
/// before that transaction commits. What it prints is the job's log; it never holds the owner's
/// address. It ends with 0 when the team is made, 1 when it is refused or fails, 2 when it is not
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

    /// <summary>How long the owner's invitation can be accepted.</summary>
    public static readonly TimeSpan InvitationLifetime = TimeSpan.FromDays(7);

    /// <summary>The longest name a team or a person is given here.</summary>
    public const int NameLength = 100;

    /// <summary>The longest address there is (RFC 5321: a path of 256 octets, less its brackets).</summary>
    public const int AddressLength = MailAddresses.Length;

    /// <summary>
    /// TEMPORARY (#434, slice 5): whether make-team mails the owner's invitation; off until
    /// prove-mail has shown on staging that the mail key sends, from staging's domain alone, and
    /// does nothing else. The commit that turns it on
    /// takes away this switch with the link's line in the log and the refusal outside staging.
    /// </summary>
    public static readonly bool Mails = false;

    /// <summary>Runs the command.</summary>
    /// <param name="arguments">What follows the command's name: the team's name, the owner's name, the owner's address.</param>
    /// <param name="deployment">The environment the job was told it runs in, or null when it was told none.</param>
    /// <param name="open">Opens the main database as the program's login, or answers null where there is none.</param>
    /// <param name="mails">TEMPORARY (#434, slice 5): whether it mails the owner's invitation (<see cref="Mails"/>).</param>
    /// <param name="mail">What mails the owner's invitation (<see cref="MailSenders.For"/>), or null where the environment keeps no mail key.</param>
    /// <param name="output">Where it says what it did: the job's log.</param>
    /// <param name="clock">The time, for the invitation's end.</param>
    /// <returns>The program's exit code.</returns>
    public static async Task<int> RunAsync(
        IReadOnlyList<string> arguments,
        Deployment? deployment,
        Func<MainDatabase?> open,
        bool mails,
        IMailSender? mail,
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

        if (mails && mail is null)
        {
            output.WriteLine(
                $"{Name}: refused: this environment keeps no mail key ({MailKeySecret.Variable}), so the owner's invitation cannot be mailed. Nothing is made."
            );
            return 1;
        }

        await using var database = open();
        if (database is null)
        {
            output.WriteLine($"{Name}: refused: this environment has no database. Nothing is made.");
            return 1;
        }

        var address = given.ToLowerInvariant();
        var token = InvitationLink.NewToken();
        var expires = clock.GetUtcNow() + InvitationLifetime;
        var mailed = false;
        TeamMaking result;
        try
        {
            result = await new SignInDatabase(database).MakeTeamAsync(
                new NewTeam(team, owner, address, InvitationLink.HashOf(token), expires),
                async made =>
                {
                    // Before the commit (the class's remarks): what this throws rolls the team back.
                    if (mails && mail is not null)
                    {
                        var invitation = InvitationMail.Compose(here, address, team, owner, new InvitationLink(made.Team, token));
                        await mail.SendAsync(invitation, cancel);
                        mailed = true;
                    }
                },
                cancel
            );
        }
        catch (MailFailed failed)
        {
            output.WriteLine($"{Name}: failed: the owner's invitation was not mailed ({failed.Message}). Nothing is made.");
            if (failed.MayHaveBeenSent)
            {
                output.WriteLine($"{Name}: whether it was sent is not known; if it arrives, its link opens nothing.");
            }

            return 1;
        }
        catch (DatabaseException failed) when (mailed)
        {
            output.WriteLine($"{Name}: failed after the owner's invitation was mailed: {failed.Message}. {DeadLink}");
            return 1;
        }
        catch (DatabaseException failed)
        {
            output.WriteLine($"{Name}: failed: {failed.Message}.");
            return 1;
        }
        catch (OperationCanceledException) when (mailed)
        {
            output.WriteLine($"{Name}: cancelled after the owner's invitation was mailed. {DeadLink}");
            throw;
        }

        switch (result)
        {
            case TeamMaking.Made made:
                output.WriteLine(
                    $"{Name}: made team {made.Team} (\"{team}\"), its owner's person {made.Person} (\"{owner}\") and the owner's "
                        + $"invitation {made.Invitation}, which can be accepted until {expires:yyyy-MM-dd HH:mm} UTC."
                );
                if (mailed)
                {
                    output.WriteLine($"{Name}: mailed the owner's invitation to the owner's address.");
                }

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
    /// What follows a failure after the send: nothing is made, and the link mailed cannot be made
    /// to work or sent again, since the database keeps only its token's hash.
    /// </summary>
    private const string DeadLink =
        "Nothing is made, and the link the owner was mailed opens nothing; it cannot be sent again, since only its token's hash was kept. Run make-team again.";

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

        // A plain address (MailAddresses.IsPlain), which a message's header can hold as it is.
        // Lower-cased before it is stored; anything beyond ASCII is refused rather than lower-cased
        // two ways (here and by the database's check).
        return MailAddresses.IsPlain(address)
            ? null
            : $"the owner's address is not one that is mailed: ASCII letters, digits and . _ + - before one @, a domain of two or more labels after it, at most {AddressLength} characters";
    }

    /// <summary>
    /// A name's own limits, then what keeps it out of a message's text (<see cref="MailText"/>):
    /// a name goes into the owner's invitation as it is written.
    /// </summary>
    private static string? NameRefusal(string name) =>
        name.Length == 0 || string.IsNullOrWhiteSpace(name) ? "is empty"
        : name.Length > NameLength ? $"is longer than {NameLength} characters"
        : name.Trim().Length != name.Length ? "begins or ends with a space"
        : name.Any(char.IsControl) ? "holds a control character"
        : MailText.Refusal(name);
}
