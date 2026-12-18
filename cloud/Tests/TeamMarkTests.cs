using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using InfernoCloud.Data;
using InfernoCloud.SignIn;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// A team marked for deletion by its owner on the members page (#433, rulings 20, 107 and 109;
/// #434 B8; 0010), through the sign-in service's route: the owner alone, with a team's pass the
/// passkey made within two minutes and the team's name typed as it is; what the mark writes (the
/// registry's row, the trigger's audit row naming the owner's person, the owner's event) and nothing
/// else, every row of every table read before and after; what the team's ways in do while it is
/// marked and once it is restored; and every refusal, alike, changing nothing.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class TeamMarkTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Done = """{"deleted":true}""";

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

    /// <summary>A pass planted in the database, the account's or a team's: the token the page would hold, made <paramref name="ago"/> before now.</summary>
    private async Task<string> PlantedPassAsync(Guid user, Guid? team, string ago = "0 seconds")
    {
        var pass = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        await HandAsync(
            """
            insert into account.page_pass (user_id, team_id, pass_hash, created_at, expires_at)
            values (@user, @team, @hash, now() - cast(@ago as interval), now() - cast(@ago as interval) + interval '5 minutes')
            """,
            ("user", user),
            ("team", team is { } given ? given : (object)DBNull.Value),
            ("hash", SHA256.HashData(Base64Url.DecodeFromChars(pass))),
            ("ago", ago)
        );
        return pass;
    }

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

    /// <summary>The rows of <paramref name="from"/> that <paramref name="to"/> does not have, each with its table.</summary>
    private static List<(string Table, JsonObject Row)> Missing(Dictionary<string, HashSet<string>> from, Dictionary<string, HashSet<string>> to) =>
        [.. from.SelectMany(table => table.Value.Except(to[table.Key]).Select(row => (table.Key, JsonNode.Parse(row)!.AsObject())))];

    private static string? Text(JsonObject row, string column) => row[column]?.GetValue<string>();

    private static string Body(string pass, string name) => new JsonObject { ["pass"] = pass, ["name"] = name }.ToJsonString();

    /// <summary>Whether the guard admits the sign-in of the token's hash, in a request of the web server's, rolled back.</summary>
    private async Task<bool> AdmitsAsync(byte[] hash)
    {
        await using var database = cluster.As(TestCluster.Logins.Server, errorDetail: true);
        await using var connection = await database.OpenConnectionAsync(Cancel);
        await using var transaction = await connection.BeginTransactionAsync(Cancel);
        try
        {
            await World.EnterAsync(connection, hash, Cancel);
            return true;
        }
        catch (PostgresException refused) when ((refused.SqlState, refused.MessageText) == ("28000", "guard: refused"))
        {
            return false;
        }
    }

    /// <summary>A pending invitation of the team, to a new address and naming a new person: its id.</summary>
    private async Task<Guid> InviteAsync(TeamOf team)
    {
        var id = Guid.CreateVersion7();
        await HandAsync(
            """
            insert into team.person (team_id, id, name) values (@team, @person, 'Dee Driver');
            insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
            values (@team, @id, 'dee@example.com', 'driver', @person, @by, @hash, now() + interval '7 days')
            """,
            ("team", team.Team),
            ("person", Guid.CreateVersion7()),
            ("id", id),
            ("by", team.Person),
            ("hash", World.MadeUp())
        );
        return id;
    }

    /// <summary>
    /// The mark's statement (<see cref="SignInSql.MarkTeam"/>) counts its 14 days in UTC, as the
    /// registry's trigger does, so the trigger takes it in a session of any zone: UTC; Los Angeles
    /// today; and a zone with Los Angeles's offsets whose clocks go forward 7 days from now (a POSIX
    /// rule the test sets), where 14 days of the session's clock are an hour short of 14 days of
    /// UTC. The team is marked, its purge 14 days of UTC after the mark; and the same with no
    /// account, as the operator's mark of a team with no owner sends it.
    /// </summary>
    [Theory]
    [InlineData("UTC")]
    [InlineData("America/Los_Angeles")]
    [InlineData("Los Angeles's offsets, its clocks forward 7 days from now")]
    public async Task TheMarksStatementIsTakenInASessionOfAnyZone(string zone)
    {
        var crossing = zone.StartsWith("Los Angeles's offsets", StringComparison.Ordinal);
        if (crossing)
        {
            // Jn counts the days of a year 1 to 365, never 29 February: a day early or late in a leap
            // year is still inside the 14 days.
            var forward = Math.Min(DateTime.UtcNow.AddDays(7).DayOfYear, 365);
            zone = $"PST8PDT,J{forward},J{(forward + 179) % 365 + 1}";
        }

        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var marks = new List<string>();
        foreach (var (team, user) in new[] { (alpha.Team, (object)alpha.User), (bravo.Team, DBNull.Value) })
        {
            await World.AsSignInAsync(
                cluster,
                async connection =>
                {
                    await connection.RunAsync($"set local time zone '{zone}'", Cancel);
                    // The session's own 14 days differ from UTC's where its clocks change within them.
                    Assert.Equal(
                        crossing,
                        await connection.ScalarAsync<bool>("select now() + interval '14 days' <> (now() at time zone 'UTC' + interval '14 days') at time zone 'UTC'", Cancel)
                    );
                    Assert.Equal(1, await connection.RunAsync(SignInSql.MarkTeam.Text, Cancel, ("team", team), ("User", user)));
                    marks.Add(
                        await connection.ScalarAsync<string>(
                            "select format('%s, %s seconds, by %s', status, extract(epoch from purge_after - deleted_at)::bigint, coalesce(deleted_by::text, 'nobody')) from operator.team where id = @team",
                            Cancel,
                            ("team", team)
                        )
                    );
                },
                Cancel
            );
        }

        Assert.Equal([$"deleted, 1209600 seconds, by {alpha.User}", "deleted, 1209600 seconds, by nobody"], marks);
    }

    /// <summary>
    /// The owner marks the team, its name typed as it is: the registry's row is `deleted`, marked
    /// now and purged 14 days on, by the owner's account, the rest of it as it was; the trigger's
    /// audit row for the mark names the owner's person; the owner's account has its event; no other
    /// row of any table changes, another team's included. Then the team admits nobody: the owner's sign-in and an
    /// admin's, an admin's team pass made before the mark, the owner's own pass again; its pending
    /// invitation is still pending; and the owner's account page lists it. Restored, it is as it was:
    /// both sign-ins and the admin's pass work again, and the invitation is still pending.
    /// </summary>
    [Fact]
    public async Task TheOwnerMarksTheTeamAndNothingElseChanges()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var (_, admin) = await World.AddMemberAsync(cluster, alpha, "Ada Admin", "admin", Cancel);
        var admins = await World.SignInAsync(cluster, alpha.Team, admin, Cancel);
        var invitation = await InviteAsync(alpha);
        var adminPass = await PlantedPassAsync(admin, alpha.Team);
        var pass = await PlantedPassAsync(alpha.User, alpha.Team);
        Assert.Equal((true, true, true), (await AdmitsAsync(alpha.Hash), await AdmitsAsync(admins), await AdmitsAsync(bravo.Hash)));

        var before = await EveryRowAsync();
        var mark = site.Log.Lines.Count;
        var marked = await site.PostAsync(SignInApi.DeleteTeamPath, Body(pass, "alpha"));

        Assert.Equal((HttpStatusCode.OK, Done, true), (marked.Status, marked.Body, marked.NoStore));
        Assert.Equal(
            [$"Information: Team {alpha.Team} was marked for deletion by its owner, account {alpha.User}: it is purged in 14 days unless it is restored."],
            site.Log.Since(mark)
        );
        var after = await EveryRowAsync();
        var (gone, came) = (Missing(before, after), Missing(after, before));
        var was = Assert.Single(gone).Row;
        Assert.Equal($"operator.team {alpha.Team} active", $"{gone[0].Table} {Text(was, "id")} {Text(was, "status")}");
        Assert.Equal(["account.user_security_event", "operator.team", "team.audit_outbox"], came.Select(each => each.Table).Order(StringComparer.Ordinal));
        var now = came.Single(each => each.Table == "operator.team").Row;
        var (deletedAt, purgeAfter) = (DateTimeOffset.Parse(Text(now, "deleted_at")!), DateTimeOffset.Parse(Text(now, "purge_after")!));
        Assert.Equal(("deleted", alpha.User.ToString("D"), TimeSpan.FromDays(14)), (Text(now, "status"), Text(now, "deleted_by"), purgeAfter - deletedAt));
        Assert.InRange(deletedAt, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(1));
        foreach (var column in new[] { "status", "deleted_at", "purge_after", "deleted_by" })
        {
            was.Remove(column);
            now.Remove(column);
        }

        Assert.Equal(was.ToJsonString(), now.ToJsonString());
        var audit = came.Single(each => each.Table == "team.audit_outbox").Row;
        Assert.Equal(
            $"{alpha.Team} person {alpha.Person}: team marked for deletion team {alpha.Team}, status active to deleted",
            $"{Text(audit, "team_id")} {Text(audit, "actor_kind")} {Text(audit, "actor_id")}: {Text(audit, "action")} {Text(audit, "target_kind")} {Text(audit, "target_id")}, {Text(audit, "detail")!.Split(", ")[0]}"
        );
        var recorded = came.Single(each => each.Table == "account.user_security_event").Row;
        Assert.Equal(
            (alpha.User.ToString("D"), "team deleted", $"team {alpha.Team}"),
            (Text(recorded, "user_id"), Text(recorded, "kind"), Text(recorded, "detail"))
        );

        // Marked: nobody is admitted, by any way in made before the mark; another team is as it was.
        Assert.Equal((false, false, true), (await AdmitsAsync(alpha.Hash), await AdmitsAsync(admins), await AdmitsAsync(bravo.Hash)));
        var read = await site.PostAsync(SignInApi.ReadMembersPath, new JsonObject { ["pass"] = adminPass }.ToJsonString());
        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (read.Status, read.Body));
        Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsync(SignInApi.DeleteTeamPath, Body(pass, "alpha"))).Status);
        Assert.Equal(
            "pending",
            await Look<string>(
                "select case when accepted_at is null and revoked_at is null then 'pending' else 'closed' end from team.invitation where id = @id",
                ("id", invitation)
            )
        );
        var account = await PlantedPassAsync(alpha.User, null);
        var listed = await site.PostAsync(SignInApi.TeamsDeletingPath, new JsonObject { ["pass"] = account }.ToJsonString());
        var only = Assert.Single(JsonNode.Parse(listed.Body)!["teams"]!.AsArray())!.AsObject();
        Assert.Equal((alpha.Team.ToString("D"), "deleted"), (only["team"]!.GetValue<string>(), only["status"]!.GetValue<string>()));

        // Restored by the owner: the team as it was.
        var restored = await site.PostAsync(
            SignInApi.RestoreTeamPath,
            new JsonObject { ["pass"] = account, ["team"] = alpha.Team.ToString("D") }.ToJsonString()
        );
        Assert.Equal((HttpStatusCode.OK, """{"done":true}"""), (restored.Status, restored.Body));
        Assert.Equal((true, true), (await AdmitsAsync(alpha.Hash), await AdmitsAsync(admins)));
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(SignInApi.ReadMembersPath, new JsonObject { ["pass"] = adminPass }.ToJsonString())).Status);
        Assert.Equal(
            "pending",
            await Look<string>(
                "select case when accepted_at is null and revoked_at is null then 'pending' else 'closed' end from team.invitation where id = @id",
                ("id", invitation)
            )
        );
    }

    /// <summary>
    /// Refused alike, with the one answer, its reason in the log, and every row of every table as it
    /// was: an admin's, an engineer's and a support membership's fresh team pass; the owner's
    /// account pass, which names no team; the owner's team pass made three minutes before (the
    /// mark takes the passkey again) and one expired; the owner's pass of a team that is marked
    /// already, or suspended; a name that is not the team's, by a capital, a space or nothing; and a
    /// body that is not the route's (a team named in it, which the route never takes, or no name).
    /// </summary>
    [Fact]
    public async Task EveryOtherMarkIsRefusedAlikeAndChangesNothing()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var marked = await World.MakeTeamAsync(cluster, "marked", Cancel);
        var suspended = await World.MakeTeamAsync(cluster, "suspended", Cancel);
        var (_, admin) = await World.AddMemberAsync(cluster, alpha, "Ada Admin", "admin", Cancel);
        var (_, engineer) = await World.AddMemberAsync(cluster, alpha, "Eve Engineer", "engineer", Cancel);
        var (support, helper) = await World.AddMemberAsync(cluster, alpha, "Sam Support", "viewer", Cancel);
        await HandAsync(
            "update team.membership set support_reason = 'Looking into a report from the team', by_operator = true, ends_at = created_at + interval '24 hours' where id = @id",
            ("id", support)
        );
        await TeamDeletionTests.MarkAsync(cluster, marked.Team, marked.User, Cancel);
        await HandAsync("update operator.team set status = 'suspended', status_reason = 'unpaid' where id = @team", ("team", suspended.Team));
        var fresh = await PlantedPassAsync(alpha.User, alpha.Team);
        (string What, string Body, string Why)[] refusals =
        [
            ("an admin's pass", Body(await PlantedPassAsync(admin, alpha.Team), "alpha"), "the pass's account is not the owner of an active team"),
            ("an engineer's pass", Body(await PlantedPassAsync(engineer, alpha.Team), "alpha"), "the pass's account is not the owner of an active team"),
            ("a support membership's pass", Body(await PlantedPassAsync(helper, alpha.Team), "alpha"), "the pass's account is not the owner of an active team"),
            ("the owner's account pass", Body(await PlantedPassAsync(alpha.User, null), "alpha"), "the pass is not a team's pass that is unexpired"),
            ("a pass made three minutes before", Body(await PlantedPassAsync(alpha.User, alpha.Team, "3 minutes"), "alpha"), "the pass was not made by its passkey within the last two minutes"),
            ("a pass expired", Body(await PlantedPassAsync(alpha.User, alpha.Team, "6 minutes"), "alpha"), "the pass is not a team's pass that is unexpired"),
            ("a team marked already", Body(await PlantedPassAsync(marked.User, marked.Team), "marked"), "the pass's account is not the owner of an active team"),
            ("a team suspended", Body(await PlantedPassAsync(suspended.User, suspended.Team), "suspended"), "the pass's account is not the owner of an active team"),
            ("the name capitalised", Body(fresh, "Alpha"), "the name typed is not the team's"),
            ("the name with a space", Body(fresh, "alpha "), "the name typed is not the team's"),
            ("no name", Body(fresh, ""), "the name typed is not the team's"),
            ("another team's name", Body(fresh, "marked"), "the name typed is not the team's"),
            ("a team named", new JsonObject { ["pass"] = fresh, ["name"] = "alpha", ["team"] = alpha.Team.ToString("D") }.ToJsonString(), "the body is not the route's JSON"),
            ("no name at all", new JsonObject { ["pass"] = fresh }.ToJsonString(), "the body is not the route's JSON"),
            ("a pass that is no pass", Body("not-a-pass", "alpha"), "the pass is not 32 bytes in base64url"),
        ];
        var before = await EveryRowAsync();

        foreach (var (what, body, why) in refusals)
        {
            var mark = site.Log.Lines.Count;
            var answer = await site.PostAsync(SignInApi.DeleteTeamPath, body);
            Assert.True(answer.Status == HttpStatusCode.BadRequest, $"{what}: {answer.Status}");
            Assert.Equal(Answer.RefusedBody, answer.Body);
            Assert.True(
                site.Log.Since(mark).Any(line => line.Contains(why, StringComparison.Ordinal)),
                $"{what}: the log has no refusal for {why}: {string.Join(" | ", site.Log.Since(mark))}"
            );
        }

        var after = await EveryRowAsync();
        Assert.Empty(Missing(before, after));
        Assert.Empty(Missing(after, before));
    }
}
