using System.Globalization;
using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

public static class OperatorActionCommand
{
    public const string Name = "operator-action";

    public const string Done = $"{Name}: done:";

    public const string ExecutionVariable = "CLOUD_RUN_EXECUTION";

    public const int MostActions = 20;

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

        if (log is null)
        {
            output.WriteLine($"{Name}: refused: this environment names no operator's log ({StorageOperatorLog.Variable}), which each action is written to. No action is taken.");
            return 1;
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
            string? unlogged = null;
            try
            {
                var (entryName, entry) = OperatorActionEntry.Of(action, clock.GetUtcNow(), execution);
                await log.WriteAsync(entryName, entry, cancel);
            }
            catch (OperatorLogFailed logging)
            {
                unlogged = logging.Message;
                failed = true;
            }

            if (action.Refused is { } refused)
            {
                output.WriteLine(
                    $"{Name}: action {action.Id} ({action.Kind}): {refused}.{(unlogged is null ? "" : $" The operator's log took no entry of it ({unlogged}).")}"
                );
                continue;
            }

            string outcome;
            if (unlogged is not null)
            {
                outcome = $"{Name}: failed: the operator's log took no entry of the action ({unlogged}). Nothing is done.";
            }
            else
            {
                var said = new StringWriter();
                var exit = await StepAsync(action, execution, deployment, open, mail, log, said, clock, newToken, cancel);
                outcome = string.Join(" ", said.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                if (exit is not (0 or 1) || outcome.Contains(": failed", StringComparison.Ordinal))
                {
                    failed = true;
                }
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

    private static Task<int> StepAsync(
        ActionTaken action,
        string execution,
        Deployment? deployment,
        Func<MainDatabase?> open,
        IMailSender? mail,
        IOperatorLog log,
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
            { Kind: OperatorActions.BreakGlassOpen, TeamId: { } team, SupportPersonId: { } person, Hours: { } hours, Reason: { } reason } =>
                BreakGlassCommand.RunAsync(
                    ["open", team.ToString("D"), person.ToString("D"), hours.ToString(CultureInfo.InvariantCulture), reason],
                    deployment,
                    open,
                    mail,
                    log,
                    execution,
                    said,
                    clock,
                    cancel
                ),
            { Kind: OperatorActions.BreakGlassEnd, TeamId: { } team, SupportPersonId: { } person } => BreakGlassCommand.RunAsync(
                ["end", team.ToString("D"), person.ToString("D")],
                deployment,
                open,
                mail,
                log,
                execution,
                said,
                clock,
                cancel
            ),
            { Kind: OperatorActions.EndAllAccess } => EndAllAccessAsync(open, said, cancel),
            _ => Refuse(said, "the action lacks a column its kind carries"),
        };

    private static async Task<int> EndAllAccessAsync(Func<MainDatabase?> open, TextWriter said, CancellationToken cancel)
    {
        const string name = "end-all-access";
        try
        {
            await using var database = open();
            if (database is null)
            {
                return await Refuse(said, "this environment has no database");
            }

            var ended = await new SignInDatabase(database).EndAllAccessAsync(cancel);
            said.WriteLine($"{name}: done: ended {ended.SignIns} sign-ins, {ended.Passes} passes and {ended.Codes} codes, and revoked {ended.Uploaders} uploaders.");
            return 0;
        }
        catch (DatabaseException failed)
        {
            said.WriteLine($"{name}: failed: {failed.Message}. Nothing is changed.");
            return 1;
        }
    }

    private static Task<int> Refuse(TextWriter said, string why)
    {
        said.WriteLine($"{Name}: refused: {why}. Nothing is done.");
        return Task.FromResult(1);
    }
}
