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
/// given its arguments.
/// <para>
/// With <c>--test TEAM-ID TOKEN-HASH</c> after the address it makes a test team (#976), on staging
/// or at a desk, with the id given and an invitation whose token has the SHA-256 given (lower-case
/// hex), so that the caller has the link already. It mails nothing and needs no mail key. With
/// <c>MEMBER-ADDRESS MEMBER-HASH</c> after those, it also makes a second person and their invitation,
/// always as an engineer and by the owner's person, which can be accepted once the owner has accepted.
/// </para>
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
    public const string Name = "make-team";

    public const string Mailed = $"{Name}: mailed the owner's invitation to the owner's address";

    public static readonly TimeSpan InvitationLifetime = TimeSpan.FromDays(7);

    public const int NameLength = MailText.NameLength;

    public const int AddressLength = MailAddresses.Length;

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
        var isTest = arguments is [_, _, _, "--test", _, _] or [_, _, _, "--test", _, _, _, _];
        if (!isTest && arguments.Count != 3)
        {
            output.WriteLine($"usage: {Name} TEAM OWNER-NAME ADDRESS [--test TEAM-ID TOKEN-HASH [MEMBER-ADDRESS MEMBER-HASH]]");
            return 2;
        }

        var (team, owner, given) = (arguments[0], arguments[1], arguments[2]);
        if (isTest && (deployment is null || deployment == Deployment.Production))
        {
            output.WriteLine($"{Name}: refused: a test team is never made in production, nor where the environment is not named. Nothing is made.");
            return 1;
        }

        if (deployment is not { } here)
        {
            output.WriteLine(
                $"{Name}: refused: this environment is not named ({Deployment.Variable}), so the owner's invitation cannot be mailed. Nothing is made."
            );
            return 1;
        }

        if (mail is null && !isTest)
        {
            output.WriteLine(
                $"{Name}: refused: this environment keeps no mail key ({MailKeySecret.Variable}), so the owner's invitation cannot be mailed. Nothing is made."
            );
            return 1;
        }

        // What is refused is said without the value: the address is never printed, and a name
        // that is refused may be one.
        if (Refusal(team, owner, given, isTest) is { } refusal)
        {
            output.WriteLine($"{Name}: refused: {refusal}. Nothing is made.");
            return 1;
        }

        var testTeam = Guid.Empty;
        if (isTest && (!Guid.TryParseExact(arguments[4], "D", out testTeam) || !IsHash(arguments[5])))
        {
            output.WriteLine($"{Name}: refused: a test team's id is a UUID, and its token's hash 64 lower-case hex digits. Nothing is made.");
            return 1;
        }

        NewTestMember? member = null;
        if (arguments.Count == 8)
        {
            if (MailAddresses.AsKept(arguments[6]) is not { } memberAddress || !TestAddresses.Has(memberAddress) || memberAddress == MailAddresses.AsKept(given))
            {
                output.WriteLine($"{Name}: refused: a test team's member has an address under {TestAddresses.Domain} that is not the owner's. Nothing is made.");
                return 1;
            }

            if (!IsHash(arguments[7]) || arguments[7] == arguments[5])
            {
                output.WriteLine($"{Name}: refused: the hash of the member's token is 64 lower-case hex digits, and not the owner's. Nothing is made.");
                return 1;
            }

            member = new NewTestMember(memberAddress, Convert.FromHexString(arguments[7]));
        }

        await using var database = open();
        if (database is null)
        {
            output.WriteLine($"{Name}: refused: this environment has no database. Nothing is made.");
            return 1;
        }

        var address =
            MailAddresses.AsKept(given) ?? throw new InvalidOperationException("The owner's address was not refused, but is not one an account keeps.");
        var token = isTest ? [] : newToken();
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
                    isTest ? Convert.FromHexString(arguments[5]) : InvitationLink.HashOf(token),
                    expires,
                    new InvitationCounts(
                        Asks.DayOf(clock.GetUtcNow()),
                        clock.GetUtcNow() - Invitations.Window,
                        MailDay.Of(here).Invitations,
                        Invitations.PerAddress
                    ),
                    isTest ? testTeam : null,
                    member
                ),
                async made =>
                {
                    if (isTest || mail is null)
                    {
                        return;
                    }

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
                if (made.MemberInvitation is { } second)
                {
                    output.WriteLine($"{Name}: made a second person and their invitation {second} as an engineer, which can be accepted once the owner has accepted.");
                }

                output.WriteLine(isTest ? $"{Name}: it is a test team, so nothing is mailed." : id is null ? $"{Mailed}." : $"{Mailed}; the mail service's id of the message: {id}.");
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

    private const string DeadLink =
        "Nothing is made, and the link the owner was mailed opens nothing; it cannot be sent again, since only its token's hash was kept. Run make-team again.";

    private static string Of(string? id) => id is null ? "" : $" (the mail service's id of the message: {id})";

    /// <summary>Why the arguments are refused, or null when they are not; never a value of them.</summary>
    internal static string? Refusal(string team, string owner, string address, bool isTest)
    {
        if (NameRefusal(team) is { } teamRefused)
        {
            return $"the team's name {teamRefused}";
        }

        if (NameRefusal(owner) is { } ownerRefused)
        {
            return $"the owner's name {ownerRefused}";
        }

        // Accept plain ASCII addresses so application and database lowercasing agree.
        return MailAddresses.AsKept(address) is null
                ? $"the owner's address is not one that is mailed: ASCII letters, digits and . _ + - before one @, a domain of two or more labels after it, at most {AddressLength} characters"
            : TestAddresses.Has(address) != isTest ? $"a test team's owner has an address under {TestAddresses.Domain}, and no other team's has"
            : null;
    }

    private static bool IsHash(string given) => given.Length == 64 && given.All(char.IsAsciiHexDigitLower);

    internal static string? NameRefusal(string name) => MailText.NameRefusal(name);
}
