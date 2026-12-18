using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

/// <summary>
/// <c>break-glass</c> (#434 B9; #433, rulings 72 and 110): the operator's command that lets a person
/// of the support list into a team as a viewer without the team's consent, for abuse, security or a
/// legal demand, and ends it. A program of the sign-in service's code, run as a Cloud Run job under
/// the service's own login, as make-team is (<see cref="MakeTeamCommand"/>), so that memberships
/// keep one writer. Started by hand (<c>infra/bootstrap/break_glass.sh</c>) until the master tool
/// exists:
/// <code>
/// signin/InfernoCloud.SignIn.dll break-glass open TEAM SUPPORT-PERSON-ID HOURS REASON
/// signin/InfernoCloud.SignIn.dll break-glass end TEAM SUPPORT-PERSON-ID
/// </code>
/// <c>open</c> makes the membership (<see cref="SignInDatabase.OpenBreakGlassAsync"/>), writes the
/// operator's log's entry (<see cref="IOperatorLog"/>) and mails each of the team's owner and admins
/// (<see cref="BreakGlassMail"/>), the last two before the transaction commits: an entry or a send
/// that fails rolls it all back. <c>end</c> removes it with every way in it gave
/// (<see cref="SignInDatabase.EndBreakGlassAsync"/>), with its own entry before the commit. What it
/// prints is the job's log, in plain lines, the last of which begins with the command's name and
/// says how it ended; it never holds an address or the reason. It ends with 0 when done, 1 when it
/// is refused or fails, 2 when it is not given its arguments.
/// <para>
/// The log's entry is written before the mail: a mail that fails then leaves an entry of an
/// opening begun and rolled back (an entry names an act begun, "opening"; the team's audit row and
/// the run's last line say it was not made), rather than owners told of a break-glass that has no
/// entry. A send that fails after another was
/// sent leaves those mailed told of what was not made, and the command says how many.
/// </para>
/// </summary>
public static class BreakGlassCommand
{
    /// <summary>The command's name, the first argument the image is started with after the program.</summary>
    public const string Name = "break-glass";

    /// <summary>What the last line of a run that did what it was asked begins with, which the script waits for.</summary>
    public const string Done = $"{Name}: done:";

    /// <summary>What Cloud Run tells a job's task its execution's name by.</summary>
    public const string ExecutionVariable = "CLOUD_RUN_EXECUTION";

    /// <summary>Runs the command.</summary>
    /// <param name="arguments">What follows the command's name.</param>
    /// <param name="deployment">The environment the job was told it runs in, or null when it was told none.</param>
    /// <param name="open">Opens the main database as the program's login, or answers null where there is none.</param>
    /// <param name="mail">What mails the team's owner and admins (<see cref="MailSenders.For"/>), or null where the environment keeps no mail key.</param>
    /// <param name="log">The operator's log, or null where the environment names none.</param>
    /// <param name="execution">The job's execution, written in the log's entry, or null.</param>
    /// <param name="output">Where it says what it did: the job's log.</param>
    /// <param name="clock">The time, for the day's count of mail and the entry.</param>
    /// <param name="cancel">Cancels the run.</param>
    /// <returns>The program's exit code.</returns>
    public static async Task<int> RunAsync(
        IReadOnlyList<string> arguments,
        Deployment? deployment,
        Func<MainDatabase?> open,
        IMailSender? mail,
        IOperatorLog? log,
        string? execution,
        TextWriter output,
        TimeProvider clock,
        CancellationToken cancel
    )
    {
        switch (arguments)
        {
            case ["open", var team, var person, var hours, var reason]:
                if (Ids(team, person) is not var (teamId, personId))
                {
                    output.WriteLine($"{Name}: refused: the team or the support person is not an id. Nothing is made.");
                    return 1;
                }

                if (!int.TryParse(hours, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var length))
                {
                    output.WriteLine($"{Name}: refused: the hours are not a whole number. Nothing is made.");
                    return 1;
                }

                // Said without the reason: what is refused may be anything.
                if ((SupportGrants.Refusal(reason, length) ?? MailRefusal(reason)) is { } refused)
                {
                    output.WriteLine($"{Name}: refused: {refused}. Nothing is made.");
                    return 1;
                }

                if (Missing(deployment, mail, log) is { } missing)
                {
                    output.WriteLine($"{Name}: refused: {missing}. Nothing is made.");
                    return 1;
                }

                return await OpenAsync(teamId, personId, length, reason, deployment!, open, mail!, log!, execution, output, clock, cancel);
            case ["end", var team, var person]:
                if (Ids(team, person) is not var (endTeam, endPerson))
                {
                    output.WriteLine($"{Name}: refused: the team or the support person is not an id. Nothing is changed.");
                    return 1;
                }

                if (log is null)
                {
                    output.WriteLine($"{Name}: refused: this environment names no operator's log ({StorageOperatorLog.Variable}). Nothing is changed.");
                    return 1;
                }

                return await EndAsync(endTeam, endPerson, open, log, execution, output, clock, cancel);
            default:
                output.WriteLine($"usage: {Name} open TEAM SUPPORT-PERSON-ID HOURS REASON | end TEAM SUPPORT-PERSON-ID");
                return 2;
        }
    }

    /// <summary>The two ids, as the registry and the list give them, or null.</summary>
    private static (Guid Team, Guid Person)? Ids(string team, string person) =>
        Guid.TryParseExact(team, "D", out var teamId) && Guid.TryParseExact(person, "D", out var personId) ? (teamId, personId) : null;

    /// <summary>Why the reason may not be mailed, or null; never the reason.</summary>
    private static string? MailRefusal(string reason) =>
        (MailText.Refusal(reason) ?? MailText.LinkRefusal(reason)) is { } refused ? $"the reason {refused}, and it is mailed to the team" : null;

    /// <summary>What an environment that opens a break-glass lacks, or null: its name, its mail key, its log.</summary>
    private static string? Missing(Deployment? deployment, IMailSender? mail, IOperatorLog? log) =>
        deployment is null ? $"this environment is not named ({Deployment.Variable}), so the team cannot be mailed"
        : mail is null ? $"this environment keeps no mail key ({MailKeySecret.Variable}), so the team cannot be mailed"
        : log is null ? $"this environment names no operator's log ({StorageOperatorLog.Variable})"
        : null;

    private static async Task<int> OpenAsync(
        Guid team,
        Guid person,
        int hours,
        string reason,
        Deployment here,
        Func<MainDatabase?> open,
        IMailSender mail,
        IOperatorLog log,
        string? execution,
        TextWriter output,
        TimeProvider clock,
        CancellationToken cancel
    )
    {
        await using var database = open();
        if (database is null)
        {
            output.WriteLine($"{Name}: refused: this environment has no database. Nothing is made.");
            return 1;
        }

        string? logged = null;
        var (sent, toSend) = (0, 0);
        SignInStep<BreakGlassOpened> result;
        try
        {
            var now = clock.GetUtcNow();
            result = await new SignInDatabase(database).OpenBreakGlassAsync(
                team,
                person,
                reason,
                hours,
                Asks.DayOf(now),
                MailDay.Of(here).Invitations,
                async opened =>
                {
                    // Before the commit (the class's remarks): what this throws rolls it all back.
                    // Every message is made first, so that a name the mail refuses stops the
                    // opening before the log is written.
                    var messages = opened
                        .Recipients.Select(address => BreakGlassMail.Compose(here, address, opened.TeamName, opened.SupportName, reason, opened.EndsAt))
                        .ToList();
                    var (name, entry) = OperatorLogEntry.BreakGlass(
                        "break-glass opening",
                        opened.Team,
                        opened.SupportPerson,
                        opened.Account,
                        opened.Membership,
                        clock.GetUtcNow(),
                        opened.EndsAt,
                        execution
                    );
                    await log.WriteAsync(name, entry, cancel);
                    logged = name;
                    toSend = messages.Count;
                    foreach (var message in messages)
                    {
                        await mail.SendAsync(message, cancel);
                        sent++;
                    }
                },
                cancel
            );
        }
        catch (OperatorLogFailed failed)
        {
            output.WriteLine($"{Name}: failed: the operator's log took no entry ({failed.Message}). Nothing is made, and nobody was mailed.");
            return 1;
        }
        catch (ArgumentException refused) when (logged is null)
        {
            // A stored name the mail refuses (BreakGlassMail.Compose): said by which, never by value.
            output.WriteLine($"{Name}: refused: the notice cannot be mailed ({refused.Message}). Nothing is made, nothing is logged, and nobody was mailed.");
            return 1;
        }
        catch (MailFailed failed)
        {
            output.WriteLine(
                $"{Name}: failed: the mail to the team's owner and admins failed after {sent} of {toSend} were sent{(failed.MayHaveBeenSent ? ", and the last may have been" : "")} "
                    + $"({failed.Message}). Nothing is made; the operator's log keeps {logged}, an entry of the opening rolled back, and those mailed were told of it."
            );
            return 1;
        }
        catch (DatabaseException failed) when (logged is not null)
        {
            output.WriteLine(
                $"{Name}: failed after the log's entry{(sent > 0 ? $" and {sent} of {toSend} mails" : "")}: {failed.Message}. Nothing is made; the operator's log keeps {logged}, an entry of the opening rolled back."
            );
            return 1;
        }
        catch (DatabaseException failed)
        {
            output.WriteLine($"{Name}: failed: {failed.Message}. Nothing is made.");
            return 1;
        }

        switch (result)
        {
            case SignInStep<BreakGlassOpened>.Done { Made: var made }:
                output.WriteLine(
                    $"{Done} opened team {made.Team} (\"{made.TeamName}\") to {made.SupportPerson} (\"{made.SupportName}\") as membership {made.Membership}, "
                        + $"until {made.EndsAt.UtcDateTime:yyyy-MM-dd HH:mm} UTC{(made.Replaced ? ", replacing an ended support membership" : "")}"
                        + $"{(made.EarlierWaysInEnded > 0 ? $" and ending {made.EarlierWaysInEnded} earlier ways in" : "")}; "
                        + $"mailed {sent} owners and admins; the operator's log keeps {logged}."
                );
                return 0;
            case SignInStep<BreakGlassOpened>.Refused { Why: var why }:
                output.WriteLine($"{Name}: refused: {why}. Nothing is made.");
                return 1;
            default:
                throw new InvalidOperationException($"{Name}: no answer for {result}.");
        }
    }

    private static async Task<int> EndAsync(
        Guid team,
        Guid person,
        Func<MainDatabase?> open,
        IOperatorLog log,
        string? execution,
        TextWriter output,
        TimeProvider clock,
        CancellationToken cancel
    )
    {
        await using var database = open();
        if (database is null)
        {
            output.WriteLine($"{Name}: refused: this environment has no database. Nothing is changed.");
            return 1;
        }

        string? logged = null;
        SignInStep<BreakGlassEnded> result;
        try
        {
            result = await new SignInDatabase(database).EndBreakGlassAsync(
                team,
                person,
                async ended =>
                {
                    var (name, entry) = OperatorLogEntry.BreakGlass(
                        "break-glass ending",
                        ended.Team,
                        ended.SupportPerson,
                        ended.Account,
                        ended.Membership,
                        clock.GetUtcNow(),
                        null,
                        execution
                    );
                    await log.WriteAsync(name, entry, cancel);
                    logged = name;
                },
                cancel
            );
        }
        catch (OperatorLogFailed failed)
        {
            output.WriteLine($"{Name}: failed: the operator's log took no entry ({failed.Message}). Nothing is changed.");
            return 1;
        }
        catch (DatabaseException failed)
        {
            output.WriteLine(
                $"{Name}: failed: {failed.Message}. Nothing is changed{(logged is null ? "" : $"; the operator's log keeps {logged}, an entry of the end rolled back")}."
            );
            return 1;
        }

        switch (result)
        {
            case SignInStep<BreakGlassEnded>.Done { Made: var made }:
                output.WriteLine(
                    $"{Done} ended membership {made.Membership} of {made.SupportPerson} in team {made.Team} (\"{made.TeamName}\"), "
                        + $"with {made.SignIns} sign-ins, {made.Passes} passes and {made.Codes} codes there; the operator's log keeps {logged}."
                );
                return 0;
            case SignInStep<BreakGlassEnded>.Refused { Why: var why }:
                output.WriteLine($"{Name}: refused: {why}. Nothing is changed.");
                return 1;
            default:
                throw new InvalidOperationException($"{Name}: no answer for {result}.");
        }
    }
}
