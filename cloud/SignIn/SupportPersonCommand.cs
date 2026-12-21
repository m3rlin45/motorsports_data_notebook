using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

/// <summary>
/// <c>support-person</c> (#434 B9): the operator's command that keeps the support list, the
/// people of Inferno Racing a team's owner or admin may let in from the members page. A program of
/// the sign-in service's code, run as a Cloud Run job under the service's own login, as make-team
/// is (<see cref="MakeTeamCommand"/>), so that the list and memberships keep one writer. Started by
/// the master tool's job operator-action for an action an operator approved there
/// (<see cref="OperatorActionCommand"/>), or by hand (<c>infra/bootstrap/support_person.sh</c>):
/// <code>
/// signin/InfernoCloud.SignIn.dll support-person add ADDRESS NAME
/// signin/InfernoCloud.SignIn.dll support-person remove ID
/// signin/InfernoCloud.SignIn.dll support-person list
/// </code>
/// <c>add</c> puts on the list the account whose verified address it is given, with the name teams
/// are shown, and refuses an address no account has (a support person enrols by invitation like
/// anyone) and an account on the list already. <c>remove</c> takes a person off the list by the
/// list's id and lets them out of every team that let them in, at once
/// (<see cref="SignInDatabase.RemoveSupportPersonAsync"/>); each live break-glass it ends is given
/// an entry in the operator's log, as <c>break-glass end</c> gives one, before the commit, so that
/// a removal whose entry the log does not take changes nothing. <c>list</c> prints every row, those
/// taken off included. What it prints is the job's log, in plain lines, the last of which begins
/// with the command's name and says how it ended; it never holds an address. It ends with 0 when
/// done, 1 when it is refused or fails, 2 when it is not given its arguments.
/// </summary>
public static class SupportPersonCommand
{
    public const string Name = "support-person";

    public const string Done = $"{Name}: done:";

    public static async Task<int> RunAsync(
        IReadOnlyList<string> arguments,
        Func<MainDatabase?> open,
        IOperatorLog? log,
        string? execution,
        TextWriter output,
        TimeProvider clock,
        CancellationToken cancel
    )
    {
        switch (arguments)
        {
            case ["add", var given, var name]:
                // What is refused is said without the value: the address is never printed.
                if (MakeTeamCommand.NameRefusal(name) is { } nameRefused)
                {
                    output.WriteLine($"{Name}: refused: the name {nameRefused}. Nothing is changed.");
                    return 1;
                }

                if (MailAddresses.AsKept(given) is not { } address)
                {
                    output.WriteLine($"{Name}: refused: the address is not one an account can have. Nothing is changed.");
                    return 1;
                }

                return await WithDatabaseAsync(open, output, async database =>
                {
                    switch (await database.AddSupportPersonAsync(address, name, cancel))
                    {
                        case SupportAdding.Added added:
                            output.WriteLine($"{Done} added {added.Id} (\"{name}\") to the support list.");
                            return 0;
                        case SupportAdding.NoAccount:
                            output.WriteLine($"{Name}: refused: no account has that address, verified. Nothing is changed.");
                            return 1;
                        case SupportAdding.AlreadyOnList:
                            output.WriteLine($"{Name}: refused: that account is on the support list already. Nothing is changed.");
                            return 1;
                        case var other:
                            throw new InvalidOperationException($"{Name}: no answer for {other}.");
                    }
                });
            case ["remove", var given]:
                if (!Guid.TryParseExact(given, "D", out var id))
                {
                    output.WriteLine($"{Name}: refused: the id is not one the list gives. Nothing is changed.");
                    return 1;
                }

                var logged = new List<string>();
                try
                {
                    return await WithDatabaseAsync(open, output, async database =>
                    {
                        var logFailed = false;
                        var removal = await database.RemoveSupportPersonAsync(
                            id,
                            async ended =>
                            {
                                if (ended.Count == 0)
                                {
                                    return;
                                }

                                if (log is null)
                                {
                                    if (database.SecurityLedgerConfigured)
                                    {
                                        logFailed = true;
                                        output.WriteLine($"{Name}: failed: operator log protection incomplete; ending access locally.");
                                        return;
                                    }
                                    throw new OperatorLogFailed(
                                        $"this environment names no operator's log ({StorageOperatorLog.Variable}), and {ended.Count} break-glasses would end with no entry"
                                    );
                                }

                                foreach (var each in ended)
                                {
                                    var (name, entry) = OperatorLogEntry.BreakGlass(
                                        "break-glass ending",
                                        each.Team,
                                        id,
                                        each.Account,
                                        each.Membership,
                                        clock.GetUtcNow(),
                                        null,
                                        execution
                                    );
                                    try
                                    {
                                        await log.WriteAsync(name, entry, cancel);
                                        logged.Add(name);
                                    }
                                    catch (OperatorLogFailed failed) when (database.SecurityLedgerConfigured)
                                    {
                                        logFailed = true;
                                        output.WriteLine($"{Name}: failed: operator log protection incomplete ({failed.Message}); ending access locally.");
                                    }
                                }
                            },
                            cancel
                        );
                        switch (removal)
                        {
                            case SupportRemoval.Removed removed:
                                output.WriteLine(
                                    $"{Done} took {id} (\"{removed.Name}\") off the support list, and ended {removed.Memberships} support memberships in "
                                        + $"{removed.Teams} teams, with {removed.SignIns} sign-ins, {removed.Passes} passes and {removed.Codes} codes there"
                                        + (removed.BreakGlasses == 0 ? "."
                                            : logFailed ? $"; {removed.BreakGlasses} were break-glasses; operator log protection is incomplete."
                                            : $"; {removed.BreakGlasses} were break-glasses, and the operator's log keeps {string.Join(", ", logged)}.")
                                );
                                return logFailed ? 1 : 0;
                            case SupportRemoval.NotOnList:
                                output.WriteLine($"{Name}: refused: nobody on the support list has that id. Nothing is changed.");
                                return 1;
                            case var other:
                                throw new InvalidOperationException($"{Name}: no answer for {other}.");
                        }
                    }, logged);
                }
                catch (OperatorLogFailed failed)
                {
                    output.WriteLine(
                        $"{Name}: failed: the operator's log took no entry ({failed.Message}). Nothing is changed"
                            + (logged.Count == 0 ? "." : $"; the operator's log keeps {string.Join(", ", logged)}, entries of an ending rolled back.")
                    );
                    return 1;
                }
            case ["list"]:
                return await WithDatabaseAsync(open, output, async database =>
                {
                    var list = await database.SupportListAsync(cancel);
                    foreach (var entry in list)
                    {
                        var state =
                            entry.RemovedAt is { } removed ? $"taken off {removed:yyyy-MM-dd HH:mm} UTC"
                            : entry.HasAccount ? "on the list"
                            : "on the list, its account deleted";
                        output.WriteLine($"{Name}: {entry.Id} \"{entry.Name}\", added {entry.AddedAt:yyyy-MM-dd HH:mm} UTC, {state}");
                    }

                    output.WriteLine($"{Done} {list.Count} rows on the support list.");
                    return 0;
                });
            default:
                output.WriteLine($"usage: {Name} add ADDRESS NAME | remove ID | list");
                return 2;
        }
    }

    private static async Task<int> WithDatabaseAsync(
        Func<MainDatabase?> open,
        TextWriter output,
        Func<SignInDatabase, Task<int>> work,
        IReadOnlyList<string>? logged = null
    )
    {
        await using var database = open();
        if (database is null)
        {
            output.WriteLine($"{Name}: refused: this environment has no database. Nothing is changed.");
            return 1;
        }

        try
        {
            return await work(new SignInDatabase(database));
        }
        catch (SecurityProtectionException failed) when (failed.LocallyApplied)
        {
            output.WriteLine($"{Name}: failed: {failed.Message}.");
            return 1;
        }
        catch (DatabaseException failed)
        {
            output.WriteLine(
                $"{Name}: failed: {failed.Message}. Nothing is changed"
                    + (logged is not { Count: > 0 } ? "." : $"; the operator's log keeps {string.Join(", ", logged)}, entries of an ending rolled back.")
            );
            return 1;
        }
    }
}
