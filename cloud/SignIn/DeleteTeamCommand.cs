using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

/// <summary>
/// <c>delete-team</c> (#433, ruling 108): the operator's command that marks for deletion a team with
/// no owner, which nobody in it can delete, and restores one it marked within its 14 days. A
/// program of the sign-in service's code, run as a Cloud Run job under the service's own login as
/// make-team is (<see cref="MakeTeamCommand"/>), since the registry's trigger lets that login alone
/// move a mark. Started by hand (<c>infra/bootstrap/delete_team.sh</c>) while one identity is the project's owner:
/// <code>
/// signin/InfernoCloud.SignIn.dll delete-team mark TEAM NAME
/// signin/InfernoCloud.SignIn.dll delete-team restore TEAM
/// </code>
/// <c>mark</c> marks the team whose id it is given, and whose name is the one given, where it is
/// active and has no owner (<see cref="SignInDatabase.MarkTeamByOperatorAsync"/>); the job runner
/// purges it 14 days on, as a team its owner marked. <c>restore</c> takes the mark away, where the
/// operator made it and the 14 days still run (<see cref="SignInDatabase.RestoreTeamByOperatorAsync"/>).
/// Each writes its entry in the operator's log (<see cref="IOperatorLog"/>,
/// <see cref="TeamDeletionLogEntry"/>) before its transaction commits: an entry that cannot be
/// written leaves the team as it was. Nobody is mailed: a team with no owner has no member. What it
/// prints is the job's log, in plain lines, the last of which begins with the command's name and
/// says how it ended. It ends with 0 when done, 1 when it is refused or fails, 2 when it is not
/// given its arguments.
/// </summary>
public static class DeleteTeamCommand
{
    /// <summary>The command's name, the first argument the image is started with after the program.</summary>
    public const string Name = "delete-team";

    /// <summary>What the last line of a run that did what it was asked begins with, which a script waits for.</summary>
    public const string Done = $"{Name}: done:";

    /// <summary>Where in the operator's log the command's entries are.</summary>
    public const string Folder = "team-delete";

    /// <summary>Runs the command.</summary>
    /// <param name="arguments">What follows the command's name.</param>
    /// <param name="open">Opens the main database as the program's login, or answers null where there is none.</param>
    /// <param name="log">The operator's log (<see cref="StorageOperatorLog.FromEnvironment"/>), or null where the environment names none.</param>
    /// <param name="execution">The job's execution, which the entry names, or null where it was told none.</param>
    /// <param name="output">Where it says what it did: the job's log.</param>
    /// <param name="newAttempt">Makes the id of the run's entry, so that a run again writes an entry of its own.</param>
    /// <param name="cancel">Cancels the run.</param>
    /// <returns>The program's exit code.</returns>
    public static async Task<int> RunAsync(
        IReadOnlyList<string> arguments,
        Func<MainDatabase?> open,
        IOperatorLog? log,
        string? execution,
        TextWriter output,
        Func<Guid> newAttempt,
        CancellationToken cancel
    )
    {
        (string Action, string Id, string? Name) asked;
        switch (arguments)
        {
            case ["mark", var id, var name]:
                asked = ("mark", id, name);
                break;
            case ["restore", var id]:
                asked = ("restore", id, null);
                break;
            default:
                output.WriteLine($"usage: {Name} mark TEAM NAME | restore TEAM");
                return 2;
        }

        if (!Guid.TryParseExact(asked.Id, "D", out var team))
        {
            output.WriteLine($"{Name}: refused: the team is not an id the registry gives. Nothing is changed.");
            return 1;
        }

        if (log is null)
        {
            output.WriteLine(
                $"{Name}: refused: this environment names no operator's log ({StorageOperatorLog.Variable}), so the {asked.Action} could not be recorded. Nothing is changed."
            );
            return 1;
        }

        await using var database = open();
        if (database is null)
        {
            output.WriteLine($"{Name}: refused: this environment has no database. Nothing is changed.");
            return 1;
        }

        var attempt = newAttempt();
        var entry = TeamDeletionLogEntry.NameOf(asked.Action, team, attempt);
        var written = false;
        SignInStep<OperatorMarkMoved> step;
        try
        {
            async Task Record(OperatorMarkMoved moved)
            {
                // Before the commit: what this throws rolls the move back.
                var (name, bytes) = TeamDeletionLogEntry.Of(asked.Action, moved.Team, moved.MarkedAt, moved.PurgeAfter, attempt, execution);
                await log.WriteAsync(name, bytes, cancel);
                written = true;
            }

            var signIn = new SignInDatabase(database);
            step = asked.Name is { } name
                ? await signIn.MarkTeamByOperatorAsync(team, name, Record, cancel)
                : await signIn.RestoreTeamByOperatorAsync(team, Record, cancel);
        }
        catch (OperatorLogFailed failed)
        {
            output.WriteLine($"{Name}: failed: the operator's log's entry was not written ({failed.Message}). Nothing is changed.");
            return 1;
        }
        catch (DatabaseException failed) when (written)
        {
            output.WriteLine(
                $"{Name}: failed after the operator's log's entry {entry} was written: {failed.Message}. Nothing is changed, and the entry names a {asked.Action} that was not made."
            );
            return 1;
        }
        catch (DatabaseException failed)
        {
            output.WriteLine($"{Name}: failed: {failed.Message}. Nothing is changed.");
            return 1;
        }
        catch (OperationCanceledException) when (written)
        {
            output.WriteLine($"{Name}: cancelled after the operator's log's entry {entry} was written; whether the {asked.Action} was made is not known.");
            throw;
        }

        switch (step)
        {
            case SignInStep<OperatorMarkMoved>.Done { Made: var made } when asked.Action == "mark":
                output.WriteLine(
                    $"{Done} marked team {made.Team} (\"{made.TeamName}\") for deletion at {made.MarkedAt:yyyy-MM-dd HH:mm:ss} UTC; it is purged after "
                        + $"{made.PurgeAfter:yyyy-MM-dd HH:mm:ss} UTC unless restored. Nobody is mailed: the team has no member. The log's entry: {entry}."
                );
                return 0;
            case SignInStep<OperatorMarkMoved>.Done { Made: var made }:
                output.WriteLine(
                    $"{Done} restored team {made.Team} (\"{made.TeamName}\"), marked at {made.MarkedAt:yyyy-MM-dd HH:mm:ss} UTC. Nobody is mailed: the team has no member. The log's entry: {entry}."
                );
                return 0;
            case SignInStep<OperatorMarkMoved>.Refused { Why: var why }:
                output.WriteLine($"{Name}: refused: {why}. Nothing is changed.");
                return 1;
            default:
                throw new InvalidOperationException($"{Name}: no answer for {step}.");
        }
    }
}
