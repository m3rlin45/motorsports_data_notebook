using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

/// <summary>
/// <c>operator-action</c> (#434 B9; slice 8, part C): the command the master tool starts, with no
/// arguments, after an operator has approved an action with a touch of a key. A program of the
/// sign-in service's code, run as a Cloud Run job under the service's own login, as make-team and
/// support-person are, so that the registry, memberships and the support list keep one writer
/// (#433, ruling 70):
/// <code>signin/InfernoCloud.SignIn.dll operator-action</code>
/// It takes the approved actions no execution has started, oldest approval first, one at a time
/// until none is left (<see cref="SignInDatabase.TakeActionAsync"/>), and does each by the
/// operator's command of its kind, run as if it had been started by hand with the action's
/// columns: <see cref="MakeTeamCommand"/> for make team, <see cref="SupportPersonCommand"/> for
/// support person add and remove. So an action does exactly what that command does, with what the
/// operator approved and nothing the job was given: a master tool taken over can make this job do
/// those kinds alone, each with the columns its kind carries, each held to its command's rules,
/// and never another program or step. What the command printed is the action's outcome, which the
/// master tool shows; neither ever holds an address. The action's address goes as it ends.
/// What it prints is the job's log, a line an action; it ends with 0 when every action it took
/// ended, done or refused, 1 when one failed or an outcome could not be written, 2 when it is
/// given arguments.
/// </summary>
public static class OperatorActionCommand
{
    /// <summary>The command's name, the first argument the image is started with after the program.</summary>
    public const string Name = "operator-action";

    /// <summary>What the last line of a run begins with.</summary>
    public const string Done = $"{Name}: done:";

    /// <summary>The variable Cloud Run names a job's execution in.</summary>
    public const string ExecutionVariable = "CLOUD_RUN_EXECUTION";

    /// <summary>The most actions one execution takes; more wait for the next.</summary>
    public const int MostActions = 20;

    /// <summary>Runs the command.</summary>
    /// <param name="arguments">What follows the command's name: nothing.</param>
    /// <param name="execution">The execution's name (<see cref="ExecutionVariable"/>), written on each action it takes.</param>
    /// <param name="deployment">The environment the job was told it runs in, or null when it was told none (make team needs it).</param>
    /// <param name="open">Opens the main database as the program's login, or answers null where there is none.</param>
    /// <param name="mail">What mails a new team's owner's invitation, or null where the environment keeps no mail key.</param>
    /// <param name="log">The operator's log, or null where the environment names none: support person remove writes an entry there of each break-glass it ends, as the command does, and is refused without it where it ends one.</param>
    /// <param name="output">Where it says what it did: the job's log.</param>
    /// <param name="clock">The time, for an invitation's end.</param>
    /// <param name="newToken">Makes an invitation's token.</param>
    /// <param name="cancel">Cancels the run.</param>
    /// <returns>The program's exit code.</returns>
    public static async Task<int> RunAsync(
        IReadOnlyList<string> arguments,
        string execution,
        Deployment? deployment,
        Func<MainDatabase?> open,
        IMailSender? mail,
        IOperatorLog? log,
        TextWriter output,
        TimeProvider clock,
        Func<byte[]> newToken,
        CancellationToken cancel
    )
    {
        if (arguments.Count != 0)
        {
            output.WriteLine($"usage: {Name} (it takes no arguments: what it does is in the actions the operator approved)");
            return 2;
        }

        var failed = false;
        var taken = 0;
        while (taken < MostActions)
        {
            ActionTaken? action;
            try
            {
                await using var database = open();
                if (database is null)
                {
                    output.WriteLine($"{Name}: refused: this environment has no database. Nothing is done.");
                    return 1;
                }

                action = await new SignInDatabase(database).TakeActionAsync(execution, cancel);
            }
            catch (DatabaseException taking)
            {
                output.WriteLine($"{Name}: failed to take an action: {taking.Message}.");
                return 1;
            }

            if (action is null)
            {
                break;
            }

            taken++;
            if (action.Refused is { } refused)
            {
                output.WriteLine($"{Name}: action {action.Id} ({action.Kind}): {refused}.");
                continue;
            }

            var said = new StringWriter();
            var exit = await StepAsync(action, execution, deployment, open, mail, log, said, clock, newToken, cancel);
            var outcome = string.Join(" ", said.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            if (exit is not (0 or 1) || outcome.Contains(": failed", StringComparison.Ordinal))
            {
                failed = true;
            }

            string? unwritten;
            try
            {
                await using var database = open();
                unwritten =
                    database is null ? "this environment has no database"
                    : await new SignInDatabase(database).EndActionAsync(action.Id, outcome, cancel) ? null
                    : "it had ended already";
            }
            catch (DatabaseException ending)
            {
                unwritten = ending.Message;
            }

            if (unwritten is not null)
            {
                output.WriteLine($"{Name}: action {action.Id} ({action.Kind}): {outcome} Its outcome could not be written: {unwritten}.");
                failed = true;
                continue;
            }

            output.WriteLine($"{Name}: action {action.Id} ({action.Kind}): {outcome}");
        }

        output.WriteLine($"{Done} took {taken} actions{(taken == MostActions ? "; any more wait for the next execution" : "")}.");
        return failed ? 1 : 0;
    }

    /// <summary>The action's one step: its kind's command, given the action's columns as its arguments.</summary>
    private static Task<int> StepAsync(
        ActionTaken action,
        string execution,
        Deployment? deployment,
        Func<MainDatabase?> open,
        IMailSender? mail,
        IOperatorLog? log,
        TextWriter said,
        TimeProvider clock,
        Func<byte[]> newToken,
        CancellationToken cancel
    ) =>
        action switch
        {
            { Kind: OperatorActions.MakeTeam, Name: { } team, OwnerName: { } owner, Email: { } address } => MakeTeamCommand.RunAsync(
                [team, owner, address],
                deployment,
                open,
                mail,
                said,
                clock,
                newToken,
                cancel
            ),
            { Kind: OperatorActions.SupportPersonAdd, Name: { } name, Email: { } address } => SupportPersonCommand.RunAsync(
                ["add", address, name],
                open,
                log,
                execution,
                said,
                clock,
                cancel
            ),
            { Kind: OperatorActions.SupportPersonRemove, SupportPersonId: { } person } => SupportPersonCommand.RunAsync(
                ["remove", person.ToString("D")],
                open,
                log,
                execution,
                said,
                clock,
                cancel
            ),
            _ => Refuse(said, "the action lacks a column its kind carries"),
        };

    private static Task<int> Refuse(TextWriter said, string why)
    {
        said.WriteLine($"{Name}: refused: {why}. Nothing is done.");
        return Task.FromResult(1);
    }
}
