using System.Diagnostics;
using InfernoCloud.Data;

namespace InfernoCloud.Tests;

// The server alone (#443 K10.4): what keeps one team's rows from another is also in every statement the services
// can send, and holds with row-level security switched off. The database alone (`DatabaseAloneTests`) is the other
// half. The sign-in service's policies let it reach every team's memberships, invitations, people and anchor rows,
// so there a statement's own binding is the only fence, with or without them.
[Collection(DatabaseCollection.Name)]
public sealed class ServerAloneTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private sealed record Proved(Sample Sample, string Name, Sender Sender, bool CrossesTeams);

    private sealed record Renamed(Guid Id, string Name);

    // Statements written unbound on purpose, here and never in the build: the proof must catch each. The web
    // server's two are held by the policies while they are on and caught once they are off, which shows that the
    // world would show a leak; the sign-in service's is caught with the policies on as well, since its policy on
    // invitations is open.
    private static class Unbound
    {
        public static readonly Statement<PersonAt, Named> Read = Statement<PersonAt, Named>.Read("select p.name from team.person p where p.id = @Person");

        public static readonly Statement<Renamed, None> Write = Statement<Renamed, None>.Write(Security.Ordinary, "update team.person p set name = @Name where p.id = @Id");

        public static readonly Statement<InvitationOf, ClosedInvitation> Close = Statement<InvitationOf, ClosedInvitation>.Write(Security.Ordinary,
            """
            update team.invitation set accepted_at = now(), email = null
            where id = @Invitation and accepted_at is null and expires_at > now()
            returning old.email, role, person_id, scoped, guardian_consent_at, invited_by
            """
        );
    }

    private static Proved[] UnboundOf(TwoTeams world) =>
        [
            new(SampleFile.Reads(Unbound.Read, new PersonAt(world.OwnerPerson), new Named("Owner of alpha")), "planted unbound read", Sender.Server, false),
            new(SampleFile.Writes(Unbound.Write, new Renamed(world.OwnerPerson, "Renamed in alpha"), 1), "planted unbound write", Sender.Server, false),
            new(
                SampleFile.Reads(Unbound.Close, new InvitationOf(world.A.Team, world.Invitation), new ClosedInvitation(world.A.InvitedAddress, "driver", world.InvitedPerson, false, null, world.OwnerPerson)),
                "planted unbound close",
                Sender.SignIn,
                false
            ),
        ];

    [Fact]
    public void EveryStatementOfTheBuildHasOneSampleAndEverySampleItsStatement()
    {
        var (statements, made) = StatementScan.OfTheBuild();
        Assert.Empty(made);

        var samples = ServerAloneSamples.Of(TwoTeams.New());
        var named = samples.Select(sample => (Name: ServerAlone.NameOf(sample.Statement), Text: sample.Statement.ToString()!)).ToList();
        Assert.All(named, sample => Assert.NotNull(sample.Name));
        Assert.Empty(named.GroupBy(sample => sample.Name).Where(twins => twins.Count() > 1).Select(twins => twins.Key));

        var built = statements.Select(found => (Name: (string?)found.Name, found.Text)).ToList();
        Assert.Empty(built.Except(named));
        Assert.Empty(named.Except(built));
        Assert.All(statements, found => Assert.NotNull(ServerAlone.SenderOf(found)));
    }

    [Fact]
    public async Task WithRowLevelSecurityOffEveryStatementTouchesItsOwnTeamAlone()
    {
        var (statements, made) = StatementScan.OfTheBuild();
        Assert.Empty(made);
        var world = TwoTeams.New();
        var samples = ServerAloneSamples.Of(world).ToDictionary(sample => ServerAlone.NameOf(sample.Statement)!);
        var unbound = UnboundOf(world);
        var proved = statements
            .Select(found => new Proved(samples[found.Name], found.Name, ServerAlone.SenderOf(found)!.Value, found.CrossesTeams))
            .Concat(unbound)
            .ToList();

        await World.DeployAsync(cluster, Cancel);
        await using var superuser = cluster.AsSuperuser();
        var tables = await Tables.ReadAsync(superuser, Cancel);

        await world.PlantAsync(superuser, tables, Cancel);
        Assert.Contains("team.membership", tables.Team.Select(table => table.Name));
        foreach (var table in tables.Team)
        {
            var key = table.Key.Where(column => column != "team_id").DefaultIfEmpty("1");
            var shared = await superuser.ScalarAsync<long>(
                $"select count(*) from (select {string.Join(", ", key)} from {table.Name} where team_id = @a intersect select {string.Join(", ", key)} from {table.Name} where team_id = @b) shared",
                Cancel,
                ("a", world.A.Team),
                ("b", world.B.Team)
            );
            Assert.True(shared > 0, $"{table.Name} needs rows of both teams under the same ids for this proof: plant them in TwoTeams.");
        }

        await using var server = cluster.Service(TestCluster.Logins.Server, pool: 1);
        await using var signIn = cluster.Service(TestCluster.Logins.SignIn, pool: 1);
        await using var system = cluster.Service(TestCluster.Logins.Jobs, pool: 1);
        await using var master = cluster.Service(TestCluster.Logins.Master, pool: 1);
        var senders = new Senders(server, signIn, system, master, superuser, world.A.SignInHash, Cancel);
        var clock = Stopwatch.StartNew();

        var on = new List<string>();
        var ranOn = new List<IReadOnlyList<ServerAlone.Ran>>();
        foreach (var each in proved)
        {
            ranOn.Add(await ServerAlone.RunAsync(each.Sample, each.Name, each.Sender, each.CrossesTeams, world, tables, superuser, senders, null, on, Cancel));
        }

        var switchedOff = await ServerAlone.SwitchOffAsync(superuser, tables, Cancel);
        Assert.Equal(tables.Team.Count(), switchedOff.Length);
        Assert.Empty(await ServerAlone.StillOnAsync(superuser, Cancel));

        var off = new List<string>();
        foreach (var (each, index) in proved.Select((each, index) => (each, index)))
        {
            await ServerAlone.RunAsync(each.Sample, each.Name, each.Sender, each.CrossesTeams, world, tables, superuser, senders, ranOn[index], off, Cancel);
        }

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"{statements.Count} statements, {proved.Take(statements.Count).Sum(each => each.Sample.Runs)} runs each way, in {clock.ElapsedMilliseconds} ms."
        );

        bool Of(string line, string name) => line.StartsWith($"{name} (", StringComparison.Ordinal);
        var ofTheBuild = on.Concat(off).Where(line => !unbound.Any(each => Of(line, each.Name))).ToList();
        Assert.True(ofTheBuild.Count == 0, $"The server alone (#443 K10.4) finds {ofTheBuild.Count} thing(s):\n{string.Join("\n", ofTheBuild)}");

        // The planted statements: the web server's are held by the policies and caught without them.
        Assert.DoesNotContain(on, line => Of(line, "planted unbound read") || Of(line, "planted unbound write"));
        Assert.Contains(off, line => Of(line, "planted unbound read") && line.Contains("Owner of bravo, which only the other side's rows hold", StringComparison.Ordinal));
        Assert.Contains(off, line => Of(line, "planted unbound write") && line.Contains("the other side's row team.person", StringComparison.Ordinal));
        foreach (var lines in new[] { on, off })
        {
            Assert.Contains(lines, line => Of(line, "planted unbound close") && line.Contains("the other side's row team.invitation", StringComparison.Ordinal));
            Assert.Contains(lines, line => Of(line, "planted unbound close") && line.Contains("invited@bravo.example, which only the other side's rows hold", StringComparison.Ordinal));
        }
    }
}
