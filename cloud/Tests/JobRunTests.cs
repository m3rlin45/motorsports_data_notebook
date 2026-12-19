using System.Reflection;
using InfernoCloud.Data;
using InfernoCloud.Jobs;
using InfernoCloud.Schema;

namespace InfernoCloud.Tests;

/// <summary>
/// The job's run as its entry point starts it (<see cref="JobRun"/>), against a database, under the
/// runner's login: every kind is done, in its order, and said, so that a run that left one out
/// would fail here. A kind that fails fails the run, and the kinds after it are still done.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class JobRunTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly Logins Logins = TestCluster.Logins;

    /// <summary>The commit the run says it is, read as the run reads it.</summary>
    private static string Commit =>
        typeof(SystemDatabase).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(attribute => attribute.Key == "Commit").Value!;

    /// <summary>A run, as the job's entry point starts it, on a way to the database of the runner's own: its code, and what it printed.</summary>
    private async Task<(int Code, string[] Said)> RunAsync(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await JobRun.RunAsync(args, () => cluster.Service(Logins.Jobs, pool: ConnectionBudget.Job), new StoodInLedger(), new StoodInLedger(), output, error, Cancel);
        return (code, [.. (output + error.ToString()).Split('\n', StringSplitOptions.RemoveEmptyEntries)]);
    }

    /// <summary>One row each kind deletes or clears, due: an expired pass, a sign-in ended 31 days ago, a closed invitation, an audit entry and a support reader's entry past their 180 days.</summary>
    private async Task<(Guid Pass, Guid SignIn, Guid Invitation, Guid Audit, Guid Support)> PlantAsync(TeamOf alpha)
    {
        await using var source = cluster.AsSuperuser();
        await using var hand = await source.OpenConnectionAsync(Cancel);
        var pass = Guid.CreateVersion7();
        await hand.RunAsync(
            "insert into account.page_pass (id, user_id, pass_hash, expires_at) values (@id, @user, @hash, now() - interval '61 minutes')",
            Cancel,
            ("id", pass),
            ("user", alpha.User),
            ("hash", World.MadeUp())
        );
        var signIn = await SignInAgeTests.PlantAsync(hand, alpha.User, alpha.Team, "31 days", "59 days", "32 days");
        var invitation = Guid.CreateVersion7();
        await ClearAddressTests.PlantAsync(hand, alpha.Team, invitation, "pat@example.com", "26 hours", "1 day", revoked: "25 hours");
        var audit = await AuditAgeTests.PlantAsync(hand, alpha.Team, "181 days");
        var support = await SupportAgeTests.PlantAsync(hand, alpha.Team, "181 days");
        return (pass, signIn, invitation, audit, support);
    }

    /// <summary>What is left of the planted rows: of each, whether it is there (the invitation: whether it holds its address).</summary>
    private async Task<string> LeftAsync((Guid Pass, Guid SignIn, Guid Invitation, Guid Audit, Guid Support) planted)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<string>(
            """
            select format('pass %s, sign-in %s, its use %s, address %s, audit entry %s, support entry %s',
                exists (select from account.page_pass where id = @pass),
                exists (select from account.sign_in where id = @signIn),
                exists (select from account.sign_in_use where sign_in_id = @signIn),
                exists (select from team.invitation where id = @invitation and email is not null),
                exists (select from team.audit_outbox where id = @audit),
                exists (select from operator.support_entry where id = @support))
            """,
            Cancel,
            ("pass", planted.Pass),
            ("signIn", planted.SignIn),
            ("invitation", planted.Invitation),
            ("audit", planted.Audit),
            ("support", planted.Support)
        );
    }

    /// <summary>
    /// A run does every kind, in order, and says each; what was due is gone, and the run ends 0.
    /// The next run finds nothing.
    /// </summary>
    [Fact]
    public async Task ARunDoesEveryKind()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var planted = await PlantAsync(alpha);
        Assert.Equal("pass t, sign-in t, its use t, address t, audit entry t, support entry t", await LeftAsync(planted));

        var (code, said) = await RunAsync("run");
        Assert.Equal(0, code);
        Assert.Equal(
            [
                    $"run: commit {Commit}.",
                    "sweep: ceremonies: 0 deleted, none left",
                    "sweep: passes: 1 deleted, none left",
                    "sweep: codes: 0 deleted, none left",
                    "sweep: recoveries: 0 deleted, none left",
                    "sweep: changes of address: 0 deleted, none left",
                    "sweep: sign-ins ended over 30 days ago: 1 deleted, none left",
                    "sweep: sign-ins of a team that is gone: 0 deleted, none left",
                    "sweep: uses of a sign-in that is gone: 1 deleted, none left",
                    "clear: addresses of closed invitations: 1 cleared, none left; teams: 1 finished, 0 given up, 0 failed",
                    "audit: audit entries past 180 days: 1 deleted, none left; teams: 1 finished, 0 at the most, 0 given up, 0 failed",
                    "support: support reader's entries past 180 days: 1 deleted, none left",
                    "operator: operator's records past their ages: 0 deleted, none left",
                    "purge: teams: 0 purged, 0 found kept, 0 given up, 0 failed",
                    "run: done.",
            ],
            said
        );
        Assert.Equal("pass f, sign-in f, its use f, address f, audit entry f, support entry f", await LeftAsync(planted));

        (code, said) = await RunAsync("run");
        Assert.Equal(0, code);
        Assert.Equal(
            [
                "clear: addresses of closed invitations: 0 cleared, none left; teams: 1 finished, 0 given up, 0 failed",
                "audit: audit entries past 180 days: 0 deleted, none left; teams: 1 finished, 0 at the most, 0 given up, 0 failed",
                "support: support reader's entries past 180 days: 0 deleted, none left",
                "operator: operator's records past their ages: 0 deleted, none left",
                "purge: teams: 0 purged, 0 found kept, 0 given up, 0 failed",
                "run: done.",
            ],
            said[^6..]
        );
    }

    /// <summary>
    /// A kind the database refuses fails the run, which says so and ends 1; the kinds before and
    /// after it are still done. Here the audit entries' deletion is refused.
    /// </summary>
    [Fact]
    public async Task AFailedKindFailsTheRunAndTheOthersAreDone()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var planted = await PlantAsync(alpha);
        await using (var hand = cluster.AsSuperuser())
        {
            // A failure of the test's own: neither a wait nor a deadlock.
            await hand.RunAsync(
                """
                create function public.refuse_an_entry() returns trigger language plpgsql as $$ begin raise exception 'the test refuses this entry'; end $$;
                create trigger refuse_an_entry before delete on team.audit_outbox for each row execute function public.refuse_an_entry();
                """,
                Cancel
            );
        }

        var (code, said) = await RunAsync("run");

        Assert.Equal(1, code);
        Assert.Equal(
            [
                "clear: addresses of closed invitations: 1 cleared, none left; teams: 1 finished, 0 given up, 0 failed",
                "audit: audit entries past 180 days: 0 deleted, then failed: the database refused (P0001 the test refuses this entry); "
                    + "teams: 0 finished, 0 at the most, 0 given up, 1 failed",
                "support: support reader's entries past 180 days: 1 deleted, none left",
                "operator: operator's records past their ages: 0 deleted, none left",
                "purge: teams: 0 purged, 0 found kept, 0 given up, 0 failed",
                "run failed: a kind or the purge did not finish; the next run takes what is left.",
            ],
            said[^6..]
        );
        Assert.Equal("pass f, sign-in f, its use f, address f, audit entry t, support entry f", await LeftAsync(planted));
    }

    /// <summary>
    /// A command line that is not <c>run</c>, or <c>run</c> with a purge's figure from 1 to 100, is
    /// refused, with code 2, before any database is opened.
    /// </summary>
    [Theory]
    [InlineData]
    [InlineData("sweep")]
    [InlineData("run", "now")]
    [InlineData("run", "--purge-up-to=0")]
    [InlineData("run", "--purge-up-to=101")]
    [InlineData("run", "--purge-up-to=+5")]
    public async Task OnlyRunIsACommand(params string[] args)
    {
        var opened = false;
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await JobRun.RunAsync(
            args,
            () =>
            {
                opened = true;
                return null;
            },
            null,
            null,
            output,
            error,
            Cancel
        );
        Assert.Equal((2, "", JobRun.Usage + Environment.NewLine, false), (code, output.ToString(), error.ToString(), opened));
    }
}
