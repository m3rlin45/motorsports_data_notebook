using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using InfernoCloud.Data;
using InfernoCloud.Schema;
using InfernoCloud.Service;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The job runner's purge of a team whose 14 days are over (#434 B8; #433, rulings 107 and 108), run
/// as the job runs it, under its own login and role: what it deletes, read row by row in every table
/// before and after, against teams beside it that are marked and not due, live, or share a member;
/// its ledger entry; each step broken once, and the next run finishing; the tripwire; the rights
/// it rests on; and the sweep of a sign-in left naming a team that is gone.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class PurgeTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    private async Task HandAsync(string sql, params (string, object)[] parameters)
    {
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(sql, Cancel, parameters);
    }

    /// <summary>A run of the purge as the job runs it, on a way to the database of the runner's own.</summary>
    internal static async Task<Purged> PurgeAsync(
        TestCluster cluster,
        ILedger? ledger,
        int most = SystemDatabase.MostPurged,
        Func<PurgePoint, Guid, Task>? at = null,
        ILedger? operatorLog = null
    )
    {
        await using var database = cluster.Service(TestCluster.Logins.Jobs, pool: ConnectionBudget.Job);
        return await new SystemDatabase(database) { At = at }.PurgeAsync(ledger, operatorLog, most, "execution-1", Cancel);
    }

    private Task<Purged> PurgeAsync(ILedger? ledger, int most = SystemDatabase.MostPurged, Func<PurgePoint, Guid, Task>? at = null, ILedger? operatorLog = null) =>
        PurgeAsync(cluster, ledger, most, at, operatorLog);

    /// <summary>Every row of every table of ours, each as the JSON of the whole row, by table.</summary>
    private async Task<Dictionary<string, HashSet<string>>> EveryRowAsync()
    {
        await using var look = cluster.AsSuperuser();
        var tables = await look.ScalarAsync<string[]>(
            """
            select array_agg(format('%I.%I', n.nspname, c.relname) order by n.nspname, c.relname)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where c.relkind in ('r', 'p') and n.nspname not in ('pg_catalog', 'information_schema') and n.nspname not like 'pg\_%'
            """,
            Cancel
        );
        var rows = new Dictionary<string, HashSet<string>>();
        foreach (var table in tables)
        {
            rows[table] = [.. await look.ScalarAsync<string[]>($"select coalesce(array_agg(to_jsonb(t)::text), '{{}}') from {table} t", Cancel)];
        }

        return rows;
    }

    /// <summary>The rows of <paramref name="from"/> that <paramref name="to"/> does not have, each as its table and its JSON.</summary>
    private static SortedSet<string> Missing(Dictionary<string, HashSet<string>> from, Dictionary<string, HashSet<string>> to) =>
        [.. from.SelectMany(table => table.Value.Except(to[table.Key]).Select(row => $"{table.Key} {row}"))];

    /// <summary>A team's state as the purge leaves it: its registry row's status, or gone; its anchor row there or not; its sign-ins.</summary>
    private Task<string> StateAsync(Guid team) =>
        Look<string>(
            """
            select format('%s, anchor %s, sign-ins %s',
                coalesce((select status from operator.team where id = @team), 'gone'),
                case when exists (select from team.team where team_id = @team) then 'there' else 'gone' end,
                (select count(*) from account.sign_in where team_id = @team))
            """,
            ("team", team)
        );

    /// <summary>The last uses of a sign-in: one while it is there, none once the purge is done.</summary>
    private Task<long> UsesAsync(Guid signIn) =>
        Look<long>("select count(*) from account.sign_in_use where sign_in_id = @id", ("id", signIn));

    /// <summary>Anchor rows whose registry row is gone: never one, in any state the purge leaves.</summary>
    private Task<long> OrphanedAnchorsAsync() =>
        Look<long>("select count(*) from team.team t where not exists (select from operator.team o where o.id = t.team_id)");

    /// <summary>The claim's audit rows of the team: what each says of who acted.</summary>
    private Task<string[]> ClaimRowsAsync(Guid team) =>
        Look<string[]>(
            "select coalesce(array_agg(actor_kind || ' | ' || detail), '{}') from team.audit_outbox where team_id = @team and action = 'team taken for the purge'",
            ("team", team)
        );

    /// <summary>A team marked by its owner and its purge brought to now: due at the next run, by the trigger's own moves.</summary>
    private async Task DueAsync(TeamOf team)
    {
        await TeamDeletionTests.MarkAsync(cluster, team.Team, team.User, Cancel);
        await World.AsSignInAsync(
            cluster,
            async connection =>
                Assert.Equal(1, await connection.RunAsync("update operator.team set purge_after = now() where id = @team", Cancel, ("team", team.Team))),
            Cancel
        );
    }

    // --- What a purge deletes --------------------------------------------------------------------

    /// <summary>
    /// Alpha marked by its owner and due, bravo marked with its 14 days running, charlie live; Dee a
    /// driver of alpha and of charlie, signed in to both; alpha with a pending invitation and the
    /// support reader's past entry. A run purges alpha alone: every row of every table read before
    /// and after differs by exactly alpha's team rows (its anchor, people, memberships, invitations
    /// and audit rows), the account rows that name alpha (sign-ins, passes, codes, an invitation's
    /// ceremony) and the last uses of its sign-ins, alpha's registry row, and one new event, of
    /// alpha's owner, who marked it. Bravo, charlie, Dee's account and her charlie sign-in, and the
    /// support reader's entry are as they were. The ledger has one entry, of ids and times; and a
    /// run after finds nothing to do and changes nothing.
    /// </summary>
    [Fact]
    public async Task APurgeTakesTheTeamDueAndNothingElse()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var charlie = await World.MakeTeamAsync(cluster, "charlie", Cancel);
        var (_, dee) = await World.AddMemberAsync(cluster, alpha, "Dee Driver", "driver", Cancel);
        await World.JoinAsync(cluster, charlie.Team, dee, "Dee Driver", "driver", Cancel);
        var (deeInAlpha, deeInCharlie) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await HandAsync(
            """
            insert into account.sign_in (id, user_id, team_id, kind, credential_hash, expires_at)
            select @inAlpha, @dee, @alpha, kind, @hashAlpha, expires_at from account.sign_in where id = @owners;
            insert into account.sign_in (id, user_id, team_id, kind, credential_hash, expires_at)
            select @inCharlie, @dee, @charlie, kind, @hashCharlie, expires_at from account.sign_in where id = @owners;
            insert into account.sign_in_use (sign_in_id, last_seen_at) values (@inAlpha, now()), (@inCharlie, now());
            insert into team.person (team_id, id, name) values (@alpha, @person, 'Erin Engineer');
            insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
            values (@alpha, uuidv7(), 'erin@example.com', 'engineer', @person, @by, @token, now() + interval '7 days');
            insert into operator.support_entry (team_id, reason, login, entered_at, ends_at)
            values (@alpha, 'a look at a reported fault', 'reader@example.com', now() - interval '2 hours', now() - interval '1 hour');
            """,
            ("inAlpha", deeInAlpha),
            ("inCharlie", deeInCharlie),
            ("dee", dee),
            ("alpha", alpha.Team),
            ("charlie", charlie.Team),
            ("owners", alpha.SignIn),
            ("hashAlpha", World.MadeUp()),
            ("hashCharlie", World.MadeUp()),
            ("person", Guid.CreateVersion7()),
            ("by", alpha.Person),
            ("token", World.MadeUp())
        );
        await TeamDeletionTests.MarkAsync(cluster, bravo.Team, bravo.User, Cancel);
        await DueAsync(alpha);
        var alphasSignIns = await Look<Guid[]>("select array_agg(id) from account.sign_in where team_id = @team", ("team", alpha.Team));
        Assert.Equal(2, alphasSignIns.Length);

        var before = await EveryRowAsync();
        var ledger = new StoodInLedger();
        var purged = await PurgeAsync(ledger);
        var after = await EveryRowAsync();

        Assert.Equal(("teams: 1 purged, 0 found kept, 0 given up, 0 failed", PurgeEnd.Done), (purged.ToString(), purged.End));
        var expectedGone = new SortedSet<string>(
            before.SelectMany(table =>
                table.Value
                    .Where(row =>
                    {
                        var json = JsonNode.Parse(row)!.AsObject();
                        string? Of(string column) => json[column]?.GetValue<string>();
                        return table.Key switch
                        {
                            "operator.team" => Of("id") == alpha.Team.ToString(),
                            "operator.support_entry" => false,
                            "account.sign_in_use" => alphasSignIns.Contains(Guid.Parse(Of("sign_in_id")!)),
                            _ when table.Key.StartsWith("team.", StringComparison.Ordinal)
                                || table.Key is "account.sign_in" or "account.page_pass" or "account.auth_code" or "account.webauthn_ceremony" => Of("team_id") == alpha.Team.ToString(),
                            _ => false,
                        };
                    })
                    .Select(row => $"{table.Key} {row}")
            )
        );
        Assert.Equal(expectedGone, Missing(before, after));
        Assert.Contains(expectedGone, row => row.StartsWith("team.team ", StringComparison.Ordinal));
        Assert.Contains(expectedGone, row => row.StartsWith("team.membership ", StringComparison.Ordinal) && row.Contains(dee.ToString(), StringComparison.Ordinal));
        Assert.Contains(expectedGone, row => row.StartsWith("team.invitation ", StringComparison.Ordinal) && row.Contains("engineer", StringComparison.Ordinal));
        Assert.All(
            new[] { "account.sign_in ", "account.sign_in_use ", "account.page_pass ", "account.auth_code ", "account.webauthn_ceremony " },
            table => Assert.Contains(expectedGone, row => row.StartsWith(table, StringComparison.Ordinal))
        );

        var came = Assert.Single(Missing(after, before));
        var made = JsonNode.Parse(came["account.user_security_event ".Length..])!.AsObject();
        Assert.Equal(
            (alpha.User.ToString(), "team purged", $"team {alpha.Team}"),
            (made["user_id"]!.GetValue<string>(), made["kind"]!.GetValue<string>(), made["detail"]!.GetValue<string>())
        );
        Assert.Equal("gone, anchor gone, sign-ins 0", await StateAsync(alpha.Team));
        Assert.Equal(1L, await Look<long>("select count(*) from account.sign_in where id = @id", ("id", deeInCharlie)));
        Assert.Equal(0L, await OrphanedAnchorsAsync());

        var (name, entry) = Assert.Single(ledger.Entries);
        var (deletedAt, purgeAfter) = (
            DateTime.Parse(JsonNode.Parse(entry)!["deletedAt"]!.GetValue<string>(), null, System.Globalization.DateTimeStyles.RoundtripKind),
            DateTime.Parse(JsonNode.Parse(entry)!["purgeAfter"]!.GetValue<string>(), null, System.Globalization.DateTimeStyles.RoundtripKind)
        );
        Assert.StartsWith($"team-purged/{alpha.Team:D}-", name, StringComparison.Ordinal);
        Assert.Equal(LedgerEntry.TeamPurged(alpha.Team, deletedAt, purgeAfter, alpha.User, DateTimeOffset.UnixEpoch, null).Name, name);
        var written = JsonNode.Parse(entry)!.AsObject();
        Assert.Equal(
            ["at", "deletedAt", "deletedBy", "execution", "kind", "purgeAfter", "team"],
            written.Select(pair => pair.Key).Order(StringComparer.Ordinal)
        );
        Assert.Equal(
            ("team purged", alpha.Team.ToString(), alpha.User.ToString(), "execution-1"),
            (written["kind"]!.GetValue<string>(), written["team"]!.GetValue<string>(), written["deletedBy"]!.GetValue<string>(), written["execution"]!.GetValue<string>())
        );
        Assert.True(purgeAfter - deletedAt < TimeSpan.FromMinutes(1));

        Assert.Equal("teams: 0 purged, 0 found kept, 0 given up, 0 failed", (await PurgeAsync(ledger)).ToString());
        Assert.Empty(Missing(after, await EveryRowAsync()));
        Assert.Single(ledger.Entries);
    }

    // --- Each step broken once ----------------------------------------------------------------------

    /// <summary>A run that ends on purpose, as a job killed there would.</summary>
    private sealed class Broken() : Exception("the run ended here, on purpose");

    /// <summary>
    /// A run broken once at each step of a team's purge: inside the claim, before it commits; after
    /// it; at the ledger, which refuses the entry once; after the entry; and inside the deletion,
    /// the team's sign-ins gone and their last uses not yet, and the anchor row and the account
    /// rows gone and the registry's not yet. The owner's sign-in and its last use are there after
    /// each, and gone after the next run. Each leaves the team
    /// whole or claimed, never an anchor without its registry row, and the claim's audit row only
    /// where the claim committed. The next run purges the team; the ledger has one entry, the first
    /// written where one was; the owner one event. Where the entry was written and the team not
    /// purged, the next run's upload finds it there (Storage's 412), goes on to the deletion and
    /// writes nothing more; where it was not, the team is purging with no entry, and the next run
    /// writes it once.
    /// </summary>
    [Theory]
    [InlineData("claiming", "deleted, anchor there, sign-ins 1", 0, 0)]
    [InlineData("claimed", "purging, anchor there, sign-ins 1", 0, 1)]
    [InlineData("ledger", "purging, anchor there, sign-ins 1", 0, 1)]
    [InlineData("recorded", "purging, anchor there, sign-ins 1", 1, 1)]
    [InlineData("sign-ins gone", "purging, anchor there, sign-ins 1", 1, 1)]
    [InlineData("anchor gone", "purging, anchor there, sign-ins 1", 1, 1)]
    public async Task ARunBrokenAtAStepLeavesItForTheNextRun(string where, string left, int entries, int claims)
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await DueAsync(alpha);
        var ledger = new StoodInLedger { Refusals = where == "ledger" ? 1 : 0 };
        var point = where switch
        {
            "claiming" => PurgePoint.Claiming,
            "claimed" => PurgePoint.Claimed,
            "recorded" => PurgePoint.Recorded,
            "sign-ins gone" => PurgePoint.SignInsGone,
            "anchor gone" => PurgePoint.AnchorGone,
            _ => (PurgePoint?)null,
        };

        if (point is { } breaking)
        {
            await Assert.ThrowsAsync<Broken>(() => PurgeAsync(ledger, at: (reached, _) => reached == breaking ? throw new Broken() : Task.CompletedTask));
        }
        else
        {
            var refused = await PurgeAsync(ledger);
            Assert.Equal(
                ("teams: 0 purged, 0 found kept, 0 given up, 1 failed; failed: the ledger's entry: Storage stood in for refused it", PurgeEnd.Failed),
                (refused.ToString(), refused.End)
            );
        }

        Assert.Equal(left, await StateAsync(alpha.Team));
        Assert.Equal(1L, await UsesAsync(alpha.SignIn));
        Assert.Equal(0L, await OrphanedAnchorsAsync());
        Assert.Equal(entries, ledger.Entries.Count);
        var claimRows = await ClaimRowsAsync(alpha.Team);
        Assert.Equal(claims, claimRows.Length);
        Assert.All(claimRows, row => Assert.StartsWith($"database role {Roles.System} | status deleted to purging, marked ", row, StringComparison.Ordinal));
        var first = ledger.Entries.Values.SingleOrDefault();

        var (present, uploads) = (ledger.Present, ledger.Uploads);
        var purged = await PurgeAsync(ledger);
        Assert.Equal(("teams: 1 purged, 0 found kept, 0 given up, 0 failed", PurgeEnd.Done), (purged.ToString(), purged.End));
        Assert.Equal("gone, anchor gone, sign-ins 0", await StateAsync(alpha.Team));
        Assert.Equal(0L, await UsesAsync(alpha.SignIn));
        Assert.Equal(0L, await OrphanedAnchorsAsync());
        Assert.Equal((entries, 1), (ledger.Present - present, ledger.Uploads - uploads));
        var (_, entry) = Assert.Single(ledger.Entries);
        if (first is not null)
        {
            Assert.Equal(first, entry);
        }

        Assert.Equal(
            1L,
            await Look<long>("select count(*) from account.user_security_event where user_id = @user and kind = 'team purged'", ("user", alpha.User))
        );
    }

    // --- What is not taken -----------------------------------------------------------------------------

    /// <summary>
    /// More teams due than a run takes: none is claimed, the run fails and says how many, and a team
    /// a run claimed before is still finished, as nothing restores it. A run let through for that
    /// many purges them all.
    /// </summary>
    [Fact]
    public async Task MoreTeamsDueThanARunTakesAreNoneTakenUntilAPersonLetsThemThrough()
    {
        await World.DeployAsync(cluster, Cancel);
        var claimed = await World.MakeTeamAsync(cluster, "claimed", Cancel);
        await TeamDeletionTests.PlantAsync(cluster, claimed.Team, "purging", Cancel);
        var due = new List<Guid>();
        for (var n = 0; n < SystemDatabase.MostPurged + 1; n++)
        {
            var team = Guid.CreateVersion7();
            await HandAsync(
                "insert into operator.team (id, name) values (@team, @name); insert into team.team (team_id) values (@team)",
                ("team", team),
                ("name", $"team {n}")
            );
            await TeamDeletionTests.PlantAsync(cluster, team, "deleted", Cancel);
            due.Add(team);
        }

        var ledger = new StoodInLedger();
        var held = await PurgeAsync(ledger);
        Assert.Equal(
            (
                $"teams: 1 purged, 0 found kept, 0 given up, 0 failed, 6 not taken; failed: 6 teams are due, more than the 5 a run takes: none was taken, for a person to look; to let them through, infra/bootstrap/purge_up_to.sh ENVIRONMENT N",
                PurgeEnd.Failed
            ),
            (held.ToString(), held.End)
        );
        Assert.Equal("gone, anchor gone, sign-ins 0", await StateAsync(claimed.Team));
        Assert.Equal(6L, await Look<long>("select count(*) from operator.team where id = any(@teams) and status = 'deleted'", ("teams", due.ToArray())));
        Assert.Single(ledger.Entries);

        var through = await PurgeAsync(ledger, most: 6);
        Assert.Equal(("teams: 6 purged, 0 found kept, 0 given up, 0 failed", PurgeEnd.Done), (through.ToString(), through.End));
        Assert.Equal(0L, await Look<long>("select count(*) from operator.team where id = any(@teams)", ("teams", due.ToArray())));
        Assert.Equal(7, ledger.Entries.Count);
        Assert.All(
            ledger.Entries.Values,
            entry => Assert.Contains(JsonNode.Parse(entry)!["deletedBy"]!.GetValue<string>(), new[] { "operator", claimed.User.ToString() })
        );
    }

    /// <summary>Where the environment names no ledger, the purge takes no team and the run fails.</summary>
    [Fact]
    public async Task WithNoLedgerNoTeamIsTaken()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await DueAsync(alpha);

        var purged = await PurgeAsync(null);

        Assert.Equal(PurgeEnd.Failed, purged.End);
        Assert.EndsWith($"failed: no ledger: the environment names no bucket for it ({StorageLedger.Variable}), so no team is taken", purged.ToString(), StringComparison.Ordinal);
        Assert.Equal("deleted, anchor there, sign-ins 1", await StateAsync(alpha.Team));
        Assert.Empty(await ClaimRowsAsync(alpha.Team));
    }

    // --- A break-glass still live ----------------------------------------------------------------

    /// <summary>Alpha with a break-glass open to Sam, its membership's id, then marked and due.</summary>
    private async Task<(TeamOf Alpha, (Guid Id, Guid User, string Address) Sam, Guid Membership)> BreakGlassDueAsync()
    {
        var (alpha, _, sam) = await BreakGlassTests.SetUpAsync(cluster, Cancel);
        var (code, said) = await BreakGlassTests.RunAsync(
            cluster,
            BreakGlassTests.Opening(alpha.Team, sam.Id),
            new RecordingMail(),
            new BreakGlassTests.RecordingLog(),
            Deployment.Staging,
            Cancel
        );
        Assert.True(code == 0, said);
        var membership = await Look<Guid>("select id from team.membership where team_id = @team and by_operator", ("team", alpha.Team));
        await DueAsync(alpha);
        return (alpha, sam, membership);
    }

    /// <summary>
    /// A break-glass still live in a team purged (opened, then the team marked and brought to its
    /// purge within its hours) ends with the team, by the anchor's cascade, and the purge writes its
    /// ending in the operator's log before the deletion commits: the entry the operator's own end
    /// writes, field for field (the sign-in service's OperatorLogEntry), named for the membership and
    /// a fresh attempt. A break-glass already ended has none.
    /// </summary>
    [Fact]
    public async Task ABreakGlassStillLiveEndsWithItsEntryInTheOperatorsLog()
    {
        var (alpha, sam, membership) = await BreakGlassDueAsync();
        var ended = await World.AddMemberAsync(cluster, alpha, "Old Support", "viewer", Cancel);
        await HandAsync(
            "update team.membership set by_operator = true, support_reason = 'an earlier look', ends_at = now() - interval '1 hour' where id = @id",
            ("id", ended.Membership)
        );
        var (ledger, log) = (new StoodInLedger(), new StoodInLedger());

        var purged = await PurgeAsync(ledger, operatorLog: log);

        Assert.Equal(("teams: 1 purged, 0 found kept, 0 given up, 0 failed", PurgeEnd.Done), (purged.ToString(), purged.End));
        Assert.Equal("gone, anchor gone, sign-ins 0", await StateAsync(alpha.Team));
        var (name, written) = Assert.Single(log.Entries);
        Assert.Matches($"^break-glass/{membership:D}-ending-[0-9a-f]{{8}}-[0-9a-f]{{4}}-7[0-9a-f]{{3}}-[0-9a-f]{{4}}-[0-9a-f]{{12}}\\.json$", name);
        var entry = JsonNode.Parse(written)!.AsObject();
        var at = DateTimeOffset.Parse(entry["at"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(at > DateTimeOffset.UtcNow.AddMinutes(-5) && at <= DateTimeOffset.UtcNow);
        var (_, operators) = InfernoCloud.SignIn.OperatorLogEntry.BreakGlass("break-glass ending", alpha.Team, sam.Id, sam.User, membership, at, null, "execution-1");
        Assert.Equal(System.Text.Encoding.UTF8.GetString(operators), written);
        Assert.Single(ledger.Entries);
    }

    /// <summary>
    /// The operator's log refuses the ending once: the deletion rolls back whole, the team purging
    /// with its anchor and the break-glass, the run failed. The next run finds the ledger's entry
    /// there and writes the ending again under a new attempt's name, and purges the team.
    /// </summary>
    [Fact]
    public async Task AnEndingTheOperatorsLogRefusesLeavesTheTeamForTheNextRun()
    {
        var (alpha, _, membership) = await BreakGlassDueAsync();
        var (ledger, log) = (new StoodInLedger(), new StoodInLedger { Refusals = 1 });

        var refused = await PurgeAsync(ledger, operatorLog: log);

        Assert.Equal(
            ("teams: 0 purged, 0 found kept, 0 given up, 1 failed; failed: the operator's log: Storage stood in for refused it", PurgeEnd.Failed),
            (refused.ToString(), refused.End)
        );
        Assert.Equal("purging, anchor there, sign-ins 1", await StateAsync(alpha.Team));
        Assert.Equal(1L, await Look<long>("select count(*) from team.membership where id = @id", ("id", membership)));
        Assert.Empty(log.Entries);
        Assert.Single(ledger.Entries);

        var purged = await PurgeAsync(ledger, operatorLog: log);

        Assert.Equal(("teams: 1 purged, 0 found kept, 0 given up, 0 failed", PurgeEnd.Done), (purged.ToString(), purged.End));
        Assert.Equal("gone, anchor gone, sign-ins 0", await StateAsync(alpha.Team));
        Assert.StartsWith($"break-glass/{membership:D}-ending-", Assert.Single(log.Entries).Key, StringComparison.Ordinal);
        Assert.Equal((2, 1), (log.Uploads, ledger.Present));
    }

    /// <summary>
    /// Where the environment names no operator's log, a team with a break-glass still live is left
    /// claimed, nothing of it deleted, and the run fails; a team with none is purged all the same.
    /// </summary>
    [Fact]
    public async Task WithNoOperatorsLogATeamWithABreakGlassIsLeftClaimed()
    {
        var (alpha, _, membership) = await BreakGlassDueAsync();
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await DueAsync(bravo);

        var purged = await PurgeAsync(new StoodInLedger());

        Assert.Equal(
            (
                $"teams: 1 purged, 0 found kept, 0 given up, 1 failed; failed: the operator's log: a break-glass is live in a team being purged, and the environment names no operator's log ({StorageLedger.OperatorLogVariable}) to write its ending",
                PurgeEnd.Failed
            ),
            (purged.ToString(), purged.End)
        );
        Assert.Equal("purging, anchor there, sign-ins 1", await StateAsync(alpha.Team));
        Assert.Equal(1L, await Look<long>("select count(*) from team.membership where id = @id", ("id", membership)));
        Assert.Equal("gone, anchor gone, sign-ins 0", await StateAsync(bravo.Team));
    }

    // --- The rights it rests on --------------------------------------------------------------------

    /// <summary>
    /// What the job runner's role is refused, each in a transaction of its own as the runner's login:
    /// an anchor row of a live team, or of a marked one not claimed, is not even seen; a registry row
    /// is deleted only once purging and anchorless; an audit row is added only as the claim's, of a
    /// team being purged; a team's memberships and people are read only while it is purged, and
    /// only the columns that find a live break-glass; a security event is added only as a purged
    /// team's, for the account that marked it (a made-up 'recovery', or a 'team purged' naming
    /// another account, a team not being purged or a detail not the purge's, is refused); a
    /// sign-in is deleted only where its team is being purged or gone, so a held runner cannot
    /// sign everyone out; and the registry's name, a team's other rows and columns, and an
    /// account are beyond it.
    /// </summary>
    [Fact]
    public async Task TheJobRunnerReachesOnlyATeamBeingPurged()
    {
        await World.DeployAsync(cluster, Cancel);
        var live = await World.MakeTeamAsync(cluster, "live", Cancel);
        var marked = await World.MakeTeamAsync(cluster, "marked", Cancel);
        var claimed = await World.MakeTeamAsync(cluster, "claimed", Cancel);
        await TeamDeletionTests.MarkAsync(cluster, marked.Team, marked.User, Cancel);
        await TeamDeletionTests.PlantAsync(cluster, claimed.Team, "purging", Cancel);

        async Task<string> AsRunnerAsync(string sql, Guid team)
        {
            string came = "";
            try
            {
                await World.AsAsync(
                    cluster,
                    TestCluster.Logins.Jobs,
                    Roles.System,
                    async connection => came = $"{await connection.RunAsync(sql, Cancel, ("team", team))} rows",
                    Cancel
                );
            }
            catch (PostgresException refused)
            {
                came = refused.SqlState == PostgresErrorCodes.InsufficientPrivilege && refused.MessageText.StartsWith("permission denied", StringComparison.Ordinal)
                    ? "no right"
                    : refused.SqlState == PostgresErrorCodes.InsufficientPrivilege && refused.MessageText.EndsWith("is not the end of its purge", StringComparison.Ordinal)
                        ? "not the end"
                        : refused.SqlState == PostgresErrorCodes.InsufficientPrivilege && refused.MessageText.StartsWith("new row violates row-level security policy", StringComparison.Ordinal)
                            ? "no policy"
                            : refused.SqlState == PostgresErrorCodes.InsufficientPrivilege && refused.MessageText.EndsWith("is not the purge's of a team the account marked", StringComparison.Ordinal)
                                ? "not its event"
                                : refused.SqlState == PostgresErrorCodes.InsufficientPrivilege && refused.MessageText.EndsWith($"no rule lets {Roles.System} delete it", StringComparison.Ordinal)
                                    ? "not its sign-in"
                                    : $"{refused.SqlState}: {refused.MessageText}";
            }

            return came;
        }

        static string Event(string kind, string detail) =>
            $"insert into account.user_security_event (user_id, kind, detail) values (@team, '{kind}', '{detail}')";

        const string Entry = "insert into team.audit_outbox (team_id, actor_kind, action, target_id, target_kind) values (@team, 'x', @action, @team, 'team')";
        (string Sql, Guid Team, string Expected)[] cases =
        [
            ("delete from team.team where team_id = @team", live.Team, "0 rows"),
            ("delete from team.team where team_id = @team", marked.Team, "0 rows"),
            ("delete from operator.team where id = @team", live.Team, "not the end"),
            ("delete from operator.team where id = @team", marked.Team, "not the end"),
            ("delete from operator.team where id = @team", claimed.Team, "not the end"),
            (Entry.Replace("@action", "'team taken for the purge'", StringComparison.Ordinal), live.Team, "no policy"),
            (Entry.Replace("@action", "'membership made'", StringComparison.Ordinal), claimed.Team, "no policy"),
            ("select name from operator.team where id = @team", live.Team, "no right"),
            ("update operator.team set purge_after = now() where id = @team", marked.Team, "no right"),
            ("select role from team.membership where team_id = @team", claimed.Team, "no right"),
            ("select support_reason from team.membership where team_id = @team", claimed.Team, "no right"),
            ("select name from team.person where team_id = @team", claimed.Team, "no right"),
            ("update team.membership set ends_at = now() where team_id = @team", claimed.Team, "no right"),
            ("delete from team.membership where team_id = @team", claimed.Team, "no right"),
            ("delete from team.person where team_id = @team", claimed.Team, "no right"),
            ("delete from account.user_account where id = @team", live.User, "no right"),
            (Event("recovery", "a recovery begun from a new device"), live.User, "not its event"),
            (Event("team purged", $"team {claimed.Team}"), live.User, "not its event"),
            (Event("team purged", $"team {marked.Team}"), marked.User, "not its event"),
            (Event("team purged", $"team {live.Team}"), live.User, "not its event"),
            (Event("team purged", $"team {claimed.Team} "), claimed.User, "not its event"),
            (Event("team purged", $"team {claimed.Team}"), claimed.User, "1 rows"),
            ("delete from account.sign_in where team_id = @team", live.Team, "not its sign-in"),
            ("delete from account.sign_in where team_id = @team", marked.Team, "not its sign-in"),
            ("delete from account.sign_in", live.Team, "not its sign-in"),
            ("select email from account.user_account where id = @team", live.User, "no right"),
            ("delete from operator.support_entry where team_id = @team", claimed.Team, "no right"),
        ];
        var found = new List<string>();
        foreach (var (sql, team, expected) in cases)
        {
            var came = await AsRunnerAsync(sql, team);
            if (came != expected)
            {
                found.Add($"{sql} ({team}): {came}, not {expected}");
            }
        }

        Assert.Empty(found);
        Assert.Equal(0L, await OrphanedAnchorsAsync());
        Assert.Equal(3L, await Look<long>("select count(*) from team.team"));

        // A team's memberships and people it reads only while the team is being purged.
        async Task<string> SeenAsync(Guid team)
        {
            var seen = "";
            await World.AsAsync(
                cluster,
                TestCluster.Logins.Jobs,
                Roles.System,
                async connection =>
                    seen = await connection.ScalarAsync<string>(
                        "select format('memberships %s, people %s', (select count(*) from team.membership where team_id = @team), (select count(*) from team.person where team_id = @team))",
                        Cancel,
                        ("team", team)
                    ),
                Cancel
            );
            return seen;
        }

        Assert.Equal(
            ["memberships 0, people 0", "memberships 0, people 0", "memberships 1, people 1"],
            [await SeenAsync(live.Team), await SeenAsync(marked.Team), await SeenAsync(claimed.Team)]
        );
    }

    /// <summary>
    /// The arms that let the purge through the bounds on the runner's deletes (#702, #705): of
    /// passes, codes, invitations' ceremonies and sign-ins, a row of a team being purged, live and
    /// not due by the sweep's age, goes by the runner's own bare delete; the same row of a live
    /// team, or of a marked one whose 14 days run, is refused, each with its trigger's words. The
    /// arm admits the purging team's rows and nothing wider.
    /// </summary>
    [Theory]
    [InlineData("page_pass")]
    [InlineData("auth_code")]
    [InlineData("webauthn_ceremony")]
    [InlineData("sign_in")]
    public async Task TheBoundsLetTheRunnerDeleteARowOfATeamBeingPurgedAndNoOther(string table)
    {
        await World.DeployAsync(cluster, Cancel);
        var live = await World.MakeTeamAsync(cluster, "live", Cancel);
        var marked = await World.MakeTeamAsync(cluster, "marked", Cancel);
        var claimed = await World.MakeTeamAsync(cluster, "claimed", Cancel);
        await TeamDeletionTests.MarkAsync(cluster, marked.Team, marked.User, Cancel);
        await TeamDeletionTests.PlantAsync(cluster, claimed.Team, "purging", Cancel);

        // A row of the team's, live: for sign-ins, its owner's own, made with the team.
        async Task<Guid> RowAsync(TeamOf team)
        {
            if (table == "sign_in")
            {
                return team.SignIn;
            }

            var id = Guid.CreateVersion7();
            switch (table)
            {
                case "page_pass":
                    await HandAsync(
                        "insert into account.page_pass (id, user_id, team_id, pass_hash, expires_at) values (@id, @user, @team, @hash, now() + interval '5 minutes')",
                        ("id", id),
                        ("user", team.User),
                        ("team", team.Team),
                        ("hash", World.MadeUp())
                    );
                    break;
                case "auth_code":
                    await HandAsync(
                        "insert into account.auth_code (id, user_id, team_id, client, code_hash, pkce_challenge, expires_at) values (@id, @user, @team, 'web', @hash, @challenge, now() + interval '5 minutes')",
                        ("id", id),
                        ("user", team.User),
                        ("team", team.Team),
                        ("hash", World.MadeUp()),
                        ("challenge", World.MadeUp())
                    );
                    break;
                default:
                    await HandAsync(
                        "insert into account.webauthn_ceremony (id, kind, state, team_id, invitation_id, expires_at) values (@id, 'registration', 'a made-up state', @team, @invitation, now() + interval '5 minutes')",
                        ("id", id),
                        ("team", team.Team),
                        ("invitation", team.Invitation)
                    );
                    break;
            }

            return id;
        }

        async Task<string> DeleteAsync(Guid id)
        {
            try
            {
                var rows = 0;
                await World.AsAsync(
                    cluster,
                    TestCluster.Logins.Jobs,
                    Roles.System,
                    async connection => rows = await connection.RunAsync($"delete from account.{table} where id = @id", Cancel, ("id", id)),
                    Cancel
                );
                return $"{rows} row(s)";
            }
            catch (PostgresException refused)
            {
                return $"{refused.SqlState} {refused.MessageText}";
            }
        }

        string Refused(Guid id) =>
            table == "sign_in"
                ? $"{PostgresErrorCodes.InsufficientPrivilege} sign-in {id}: no rule lets {Roles.System} delete it"
                : SweepBoundTests.Refused(table, id);

        var (ofLive, ofMarked, ofClaimed) = (await RowAsync(live), await RowAsync(marked), await RowAsync(claimed));
        Assert.Equal(
            [Refused(ofLive), Refused(ofMarked), "1 row(s)"],
            [await DeleteAsync(ofLive), await DeleteAsync(ofMarked), await DeleteAsync(ofClaimed)]
        );
    }

    // --- The sweep of what a purge meets ---------------------------------------------------------

    /// <summary>
    /// A sign-in written as its team was purged (its membership read before the purge, its row
    /// written after) names a team that is gone: the sweep removes it, and its last use after it.
    /// </summary>
    [Fact]
    public async Task TheSweepRemovesASignInOfATeamThatIsGone()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var left = Guid.CreateVersion7();
        await HandAsync(
            """
            insert into account.sign_in (id, user_id, team_id, kind, credential_hash, expires_at)
            select @left, user_id, uuidv7(), kind, @hash, expires_at from account.sign_in where id = @owners;
            insert into account.sign_in_use (sign_in_id, last_seen_at) values (@left, now());
            """,
            ("left", left),
            ("owners", alpha.SignIn),
            ("hash", World.MadeUp())
        );

        await using var database = cluster.Service(TestCluster.Logins.Jobs, pool: ConnectionBudget.Job);
        var swept = (await new SystemDatabase(database).SweepAsync(Cancel)).Select(kind => kind.ToString()).ToArray();

        Assert.Contains("sign-ins of a team that is gone: 1 deleted, none left", swept);
        Assert.Contains("uses of a sign-in that is gone: 1 deleted, none left", swept);
        Assert.Equal(
            (0L, 1L),
            (
                await Look<long>("select count(*) from account.sign_in where id = @id", ("id", left)),
                await Look<long>("select count(*) from account.sign_in where id = @id", ("id", alpha.SignIn))
            )
        );
    }

    // --- Every team_id is purged or kept on purpose ----------------------------------------------

    /// <summary>
    /// Every table outside the team schema with a column team_id is in the purge's list, as deleted
    /// or kept, and every one it deletes has its statement, bound to the team. A new table that
    /// names a team fails here until the purge covers it; the team tables hang from the anchor row,
    /// whose cascade the catalog test holds them to.
    /// </summary>
    [Fact]
    public async Task EveryTeamIdOutsideTheTeamSchemaIsPurgedOrKeptByName()
    {
        await World.DeployAsync(cluster, Cancel);
        var found = await Look<string[]>(
            """
            select array_agg(n.nspname || '.' || c.relname order by n.nspname, c.relname)
            from pg_attribute a
            join pg_class c on c.oid = a.attrelid
            join pg_namespace n on n.oid = c.relnamespace
            where a.attname = 'team_id' and not a.attisdropped and c.relkind in ('r', 'p')
                and n.nspname not in ('team', 'pg_catalog', 'information_schema') and n.nspname not like 'pg\_%'
            """
        );
        Assert.Equal(SystemSql.TeamIdsOutsideTheTeamSchema.Select(each => each.Table).Order(StringComparer.Ordinal), found);
        string[] statements =
        [
            SystemSql.PurgeSignIns.Text,
            SystemSql.PurgePasses.Text,
            SystemSql.PurgeCodes.Text,
            SystemSql.PurgeCeremonies.Text,
        ];
        foreach (var (table, kept) in SystemSql.TeamIdsOutsideTheTeamSchema)
        {
            Assert.Equal(kept ? 0 : 1, statements.Count(text => text == $"delete from {table} where team_id = @team"));
        }
    }
}

/// <summary>
/// The ledger stood in for: create-only by name, as Storage with ifGenerationMatch=0 is, holding each
/// entry as written; refusing the next <see cref="Refusals"/> uploads.
/// </summary>
internal sealed class StoodInLedger : ILedger
{
    public ConcurrentDictionary<string, string> Entries { get; } = new(StringComparer.Ordinal);

    public int Refusals { get; set; }

    public int Uploads;

    /// <summary>Uploads that found an entry of their name there, as Storage answers 412.</summary>
    public int Present;

    public Task<bool> WriteAsync(string name, byte[] entry, CancellationToken cancel)
    {
        Interlocked.Increment(ref Uploads);
        if (Refusals > 0)
        {
            Refusals--;
            throw new LedgerFailed("Storage stood in for refused it");
        }

        if (Entries.TryAdd(name, System.Text.Encoding.UTF8.GetString(entry)))
        {
            return Task.FromResult(true);
        }

        Interlocked.Increment(ref Present);
        return Task.FromResult(false);
    }
}
