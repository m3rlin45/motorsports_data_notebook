using InfernoCloud.Client;

namespace InfernoCloud.TestTool;

/// <summary>
/// Staging's test tool (#978): it makes test teams through the operator API and acts as their users
/// with software passkeys. Each command is a call of <see cref="OperatorApi"/>, <see cref="TestUsers"/>
/// or <see cref="FixtureBuilder"/>, or the <see cref="AcceptanceRun"/> made of them (#979). It prints ids,
/// roles and test addresses, and ends with 0, 1 where a step failed, or 2 where it was not told what to do.
/// </summary>
public static class TestToolProgram
{
    private const string Usage = """
        usage: [--file PATH] COMMAND
          fixture [--new]                       the kept fixture signed in to, or a new one made
          make-team TEAM OWNER-NAME [ADDRESS]   a test team, its owner invited
          enrol ADDRESS                         a new account, by the address's invitation
          accept ADDRESS                        the invitation accepted by the account that exists
          sign-in ADDRESS [TEAM-ID]             a pass, and a session of the web app
          invite ADDRESS TEAM-ID ROLE NAME [NEW-ADDRESS]
                                                a member invited by the account of ADDRESS
          recover ADDRESS                       a new passkey, by a recovery link
          acceptance                            the acceptance run, with teams of its own, cleaned up after
        An address is under inferno.invalid; one left out is made up.
        """;

    public static async Task<int> Main(string[] args)
    {
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, press) =>
        {
            // The first ends the run, which cleans up after itself; a second one does not wait for that.
            press.Cancel = !stop.IsCancellationRequested;
            stop.Cancel();
        };
        using var handler = ServiceClient.Handler();
        return await RunAsync(
            args,
            handler,
            new Gcloud("gcloud", TimeProvider.System).SignAsync,
            new Browser("node").VisitAsync,
            Console.Out,
            Console.Error,
            TimeProvider.System,
            stop.Token
        );
    }

    public static async Task<int> RunAsync(
        string[] args,
        HttpMessageHandler handler,
        Func<CancellationToken, Task<Hidden>> sign,
        Func<Hidden, string?, CancellationToken, Task<BrowserVisit>> browse,
        TextWriter output,
        TextWriter errors,
        TimeProvider clock,
        CancellationToken cancel
    )
    {
        try
        {
            var path = UserFile.DefaultPath;
            if (args is ["--file", var given, ..])
            {
                (path, args) = (given, args[2..]);
            }

            if (args is ["acceptance"])
            {
                return await AcceptAsync(handler, sign, browse, output, clock, cancel) ? 0 : 1;
            }

            var file = UserFile.Open(path);
            var operators = new OperatorApi(handler, sign, clock);
            var users = new TestUsers(handler, operators, file, clock);
            switch (args)
            {
                case ["fixture"] or ["fixture", "--new"]:
                    var fixture = await new FixtureBuilder(operators, users, file, clock).OpenAsync(args.Length == 2, cancel);
                    foreach (var team in fixture.Teams)
                    {
                        output.WriteLine($"team {team.Id} ({team.Name})");
                        foreach (var member in team.Members)
                        {
                            output.WriteLine($"  {member.Role}: {member.Address}, signed in");
                        }
                    }

                    return 0;
                case ["make-team", var name, var owner, .. { Length: <= 1 } rest]:
                    var ownerAddress = AddressOr(rest, "owner");
                    await operators.MakeTestTeamAsync(name, owner, ownerAddress, cancel);
                    output.WriteLine($"made the team; its owner is invited at {ownerAddress}");
                    return 0;
                case ["enrol", var address]:
                    output.WriteLine($"{address} enrolled in team {await users.EnrolAsync(address, cancel)}");
                    return 0;
                case ["accept", var address]:
                    output.WriteLine($"{address} joined team {await users.AcceptAsync(address, cancel)}");
                    return 0;
                case ["sign-in", var address, .. { Length: <= 1 } rest] when TeamOf(rest, out var picked):
                    var (pass, session) = await users.SignInAsync(address, picked, cancel);
                    var read = await session.ReadAsync(cancel);
                    await session.EndAsync(cancel);
                    output.WriteLine($"account {pass.Account} signed in to team {read.Team.Id} as {read.Role}, with a pass for a change");
                    return 0;
                case ["invite", var address, var id, var role, var name, .. { Length: <= 1 } rest] when Guid.TryParse(id, out var team):
                    var invited = AddressOr(rest, role);
                    await users.InviteAsync(await users.PassAsync(address, team, cancel), role, name, invited, cancel);
                    output.WriteLine($"invited {invited} to team {team} as {role}");
                    return 0;
                case ["recover", var address]:
                    await users.RecoverAsync(address, cancel);
                    output.WriteLine($"{address} recovered, with a new passkey");
                    return 0;
                default:
                    errors.WriteLine(Usage);
                    return 2;
            }
        }
        catch (Exception failed) when (failed is ToolFailure or ServiceFailure)
        {
            errors.WriteLine(failed.Message);
            return 1;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            errors.WriteLine("Stopped.");
            return 1;
        }
        catch (Exception failed)
        {
            // Its message could hold a value of a request or of the file, so only its kind and place are said.
            errors.WriteLine($"The tool failed ({failed.GetType().Name}).");
            errors.WriteLine(failed.StackTrace);
            return 1;
        }
    }

    // The run's users are of no use after it, so their passkeys are kept in a folder that goes with it, and the
    // kept fixture stays as it is.
    private static async Task<bool> AcceptAsync(
        HttpMessageHandler handler,
        Func<CancellationToken, Task<Hidden>> sign,
        Func<Hidden, string?, CancellationToken, Task<BrowserVisit>> browse,
        TextWriter output,
        TimeProvider clock,
        CancellationToken cancel
    )
    {
        var folder = Directory.CreateTempSubdirectory("inferno-acceptance-");
        try
        {
            var file = UserFile.Open(Path.Combine(folder.FullName, "users.json"));
            var operators = new OperatorApi(handler, sign, clock);
            return await new AcceptanceRun(handler, operators, new TestUsers(handler, operators, file, clock), file, browse, output, clock).RunAsync(cancel);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static string AddressOr(string[] given, string who) =>
        given.Length == 1 ? Staging.TestAddress(given[0]) : Staging.Address(who, Staging.NewId());

    private static bool TeamOf(string[] given, out Guid? team)
    {
        var read = Guid.TryParse(given.FirstOrDefault(), out var id);
        team = read ? id : null;
        return read || given.Length == 0;
    }
}
