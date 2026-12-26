using System.Reflection;
using InfernoCloud.Data;
using InfernoCloud.Jobs;
using InfernoCloud.Schema;
using InfernoCloud.Service;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class JobRunTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly Logins Logins = TestCluster.Logins;

    private static string Commit =>
        typeof(SystemDatabase).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(attribute => attribute.Key == "Commit").Value!;

    private async Task<(int Code, string[] Said)> RunAsync(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await JobRun.RunAsync(args, () => cluster.Service(Logins.Jobs, pool: ConnectionBudget.Job), output, error, Cancel);
        return (code, [.. (output + error.ToString()).Split('\n', StringSplitOptions.RemoveEmptyEntries)]);
    }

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
                    "sweep: uses of a sign-in that is gone: 1 deleted, none left",
                    "clear: addresses of closed invitations: 1 cleared, none left; teams: 1 finished, 0 given up, 0 failed",
                    "audit: audit entries past 180 days: 1 deleted, none left; teams: 1 finished, 0 at the most, 0 given up, 0 failed",
                    "support: support reader's entries past 180 days: 1 deleted, none left",
                    "operator: operator's records past their ages: 0 deleted, none left",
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
                "run: done.",
            ],
            said[^5..]
        );
    }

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
                "run failed: a kind did not finish or an import is in trouble; the next run takes what is left.",
            ],
            said[^5..]
        );
        Assert.Equal("pass f, sign-in f, its use f, address f, audit entry t, support entry f", await LeftAsync(planted));
    }

    private sealed class Queue(int fits) : IImportQueue
    {
        public List<Guid> Added { get; } = [];

        public Task AddAsync(Guid team, Guid? file, CancellationToken cancel)
        {
            // The team's daily check can share this hour and has its own queue slot.
            if (file is null)
            {
                return Task.CompletedTask;
            }

            Added.Add(file.Value);
            return Added.Count > fits ? throw new AttemptFailed("Google answered 429 to queueing an import.") : Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData(2, 0, "imports: 2 queued.")]
    [InlineData(1, 1, "teams to check queued. Google answered 429 to queueing an import.")]
    public async Task TheFilesWhoseImportNeverStartedAreQueued(int fits, int expected, string line)
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                """
                insert into team.raw_file (team_id, id, sha256, size, name, person_id, created_at, expires_at, state, stored_at)
                select @team, uuidv7(), repeat(i::text, 64), 10, 'a.xrk', @person, now(), now() + interval '24 hours', 'stored', now() - i * interval '10 minutes'
                from generate_series(1, 3) i
                """, Cancel, ("team", alpha.Team), ("person", alpha.Person));
        }

        var queue = new Queue(fits);
        using var output = new StringWriter();
        var code = await JobRun.RunAsync(["run"], () => cluster.Service(Logins.Jobs, pool: ConnectionBudget.Job), output, output, Cancel, imports: queue);
        Assert.Equal((expected, 2), (code, queue.Added.Count));
        Assert.Contains(line, output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("failed", "10 minutes", true)]
    [InlineData("failed", "2 hours", false)] // told of an hour ago
    [InlineData("parsing", "61 minutes", true)] // this run gives it up
    [InlineData("parsed", "3 hours", true)]
    [InlineData(null, "3 hours", true)]
    [InlineData(null, "1 hour", false)]
    [InlineData("rejected", "10 minutes", false)]
    [InlineData("loaded", "10 minutes", false)]
    public async Task ARunFailsForAnImportInTrouble(string? state, string age, bool told)
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var file = Guid.CreateVersion7();
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                """
                insert into team.raw_file (team_id, id, sha256, size, name, person_id, created_at, expires_at, state, stored_at, import_state, import_at)
                values (@team, @id, repeat('a', 64), 10, 'secret name.xrk', @person, now(), now() + interval '24 hours', 'stored', now() - @age::interval,
                    nullif(@state, ''), case when @state <> '' then now() - @age::interval end)
                """, Cancel, ("team", alpha.Team), ("id", file), ("person", alpha.Person), ("state", state ?? ""), ("age", age));
        }

        using var output = new StringWriter();
        var code = await JobRun.RunAsync(["run"], () => cluster.Service(Logins.Jobs, pool: ConnectionBudget.Job), output, output, Cancel, imports: new Queue(9));
        Assert.Equal(told ? 1 : 0, code);
        Assert.Equal(told, output.ToString().Contains($"imports: file {file} of team {alpha.Team} failed, or has waited", StringComparison.Ordinal));
        Assert.DoesNotContain("secret name", output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData]
    [InlineData("sweep")]
    [InlineData("run", "now")]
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
            output,
            error,
            Cancel
        );
        Assert.Equal((2, "", "usage: InfernoCloud.Jobs run" + Environment.NewLine, false), (code, output.ToString(), error.ToString(), opened));
    }
}
