using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using InfernoCloud.Data;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

/// <summary>
/// The team's audit log on the members page (#434 B9), through the sign-in service's route: what
/// an owner and an admin are shown, newest first and a page at a time; who acted, named by the
/// team's person where that is who acted and never by the support reader's login; nothing of
/// another team's; and the one refusal to everyone else, which the statement holds as well as the
/// step. Who may read it was built without a ruling: the owner and admins.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed partial class AuditLogApiTests(TestCluster cluster)
{
    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex AnId();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static string Body(string pass, Guid? before = null) =>
        new JsonObject { ["pass"] = pass, ["before"] = before is { } given ? given.ToString("D") : null }.ToJsonString();

    private async Task HandAsync(string sql, params (string, object)[] parameters)
    {
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(sql, Cancel, parameters);
    }

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    /// <summary>A pass planted in the database, the account's or a team's: the token the page would hold.</summary>
    private async Task<string> PlantedPassAsync(Guid user, Guid? team, string lasts = "5 minutes")
    {
        var pass = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        await HandAsync(
            "insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@user, @team, @hash, now() + cast(@lasts as interval))",
            ("user", user),
            ("team", team is { } given ? given : (object)DBNull.Value),
            ("hash", SHA256.HashData(Base64Url.DecodeFromChars(pass))),
            ("lasts", lasts)
        );
        return pass;
    }

    /// <summary>An entry planted in a team's log, written now, with the id given or a new one.</summary>
    private Task EntryAsync(Guid team, string actorKind, Guid? actor, string action, string? targetKind, Guid? target, string? detail, Guid? id = null) =>
        HandAsync(
            """
            insert into team.audit_outbox (team_id, id, actor_id, actor_kind, action, target_id, target_kind, detail)
            values (@team, @id, @actor, @kind, @action, @target, @targetKind, @detail)
            """,
            ("team", team),
            ("id", id ?? Guid.CreateVersion7()),
            ("actor", actor is { } who ? who : (object)DBNull.Value),
            ("kind", actorKind),
            ("action", action),
            ("target", target is { } what ? what : (object)DBNull.Value),
            ("targetKind", targetKind is { } kind ? kind : (object)DBNull.Value),
            ("detail", detail is { } said ? said : (object)DBNull.Value)
        );

    private Task<Guid> PersonOfAsync(Guid membership) =>
        Look<Guid>("select person_id from team.membership where id = @membership", ("membership", membership));

    /// <summary>
    /// Team alpha with a member of every role, a support membership, and a second team, bravo,
    /// whose owner is alpha's driver too.
    /// </summary>
    private sealed record Crew(
        TeamOf Alpha,
        TeamOf Bravo,
        (Guid Membership, Guid User) Admin,
        (Guid Membership, Guid User) Engineer,
        (Guid Membership, Guid User) Driver,
        (Guid Membership, Guid User) Viewer,
        (Guid Membership, Guid User) Support
    );

    private async Task<Crew> CrewAsync(bool reader = false)
    {
        await World.DeployAsync(cluster, Cancel, reader);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var admin = await World.AddMemberAsync(cluster, alpha, "Ada Admin", "admin", Cancel);
        var engineer = await World.AddMemberAsync(cluster, alpha, "Eve Engineer", "engineer", Cancel);
        var driver = await World.AddMemberAsync(cluster, alpha, "Dan Driver", "driver", Cancel);
        var viewer = await World.AddMemberAsync(cluster, alpha, "Val Viewer", "viewer", Cancel);
        var support = await World.AddMemberAsync(cluster, alpha, "Inferno Racing support (Sam)", "viewer", Cancel);
        await HandAsync(
            "update team.membership set support_reason = 'Looking into a report from the team', ends_at = created_at + interval '24 hours' where id = @id",
            ("id", support.Membership)
        );
        return new Crew(alpha, bravo, admin, engineer, driver, viewer, support);
    }

    private static List<JsonElement> Entries(Answer read) => [.. read.Json.GetProperty("entries").EnumerateArray()];

    private static string? Text(JsonElement value) => value.ValueKind == JsonValueKind.Null ? null : value.GetString();

    /// <summary>
    /// An entry as a line: what was done, by whom (kind and name), to whom, and what it says
    /// besides, part by part: its kind, then its name (a former member's as "(none)"), its text, or
    /// "(a time)".
    /// </summary>
    private static string Line(JsonElement entry)
    {
        var kind = entry.GetProperty("actorKind").GetString()!;
        var details = entry.GetProperty("details").EnumerateArray().Select(Part).ToList();
        return $"{entry.GetProperty("action").GetString()} | {kind} {Text(entry.GetProperty("actorName")) ?? "-"} | {Text(entry.GetProperty("target")) ?? "-"} | {(details.Count == 0 ? "-" : string.Join(" / ", details))}";
    }

    private static string Part(JsonElement part)
    {
        Assert.Equal(["kind", "text", "name", "at"], part.EnumerateObject().Select(member => member.Name));
        var kind = part.GetProperty("kind").GetString()!;
        if (kind is AuditDetails.Member or AuditDetails.Person or AuditDetails.Owner or AuditDetails.ConfirmedBy)
        {
            return $"{kind}:{Text(part.GetProperty("name")) ?? "(none)"}";
        }

        return part.GetProperty("at").ValueKind != JsonValueKind.Null ? $"{kind}:(a time)"
            : Text(part.GetProperty("text")) is { } text ? $"{kind}:{text}"
            : kind;
    }

    /// <summary>
    /// An owner is shown every entry of the team, newest first: who acted by the team's person
    /// where that is who acted (a member by their person, an account by its membership's person,
    /// whether that membership is live or not), and by their kind alone otherwise (the operator,
    /// the support reader, a database role), never the reader's login; the person an entry names,
    /// by its membership or invitation; and what it says besides, as written, an address included.
    /// Nothing of another team's, though its entries have the same ids. An admin is shown the same.
    /// </summary>
    [Fact]
    public async Task AnOwnerAndAnAdminAreShownTheTeamsLogNewestFirstWithWhoActedByName()
    {
        var crew = await CrewAsync(reader: true);
        await using var site = new SignInSite(cluster);
        var owner = crew.Alpha.Person;
        var invitation = Guid.CreateVersion7();
        await HandAsync(
            """
            insert into team.person (team_id, id, name) values (@team, @person, 'Pat Invited');
            insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
            values (@team, @invitation, 'pat@example.com', 'engineer', @person, @owner, @hash, now() + interval '7 days')
            """,
            ("team", crew.Alpha.Team),
            ("person", Guid.CreateVersion7()),
            ("invitation", invitation),
            ("owner", owner),
            ("hash", World.MadeUp())
        );
        await EntryAsync(crew.Alpha.Team, Actor.PersonKind, owner, "invitation made", "invitation", invitation, "role engineer");
        await EntryAsync(crew.Alpha.Team, Actor.UserKind, crew.Driver.User, "address changed", "membership", crew.Driver.Membership, "from old@example.com to new@example.com");
        await EntryAsync(crew.Alpha.Team, Actor.OperatorKind, null, "membership made", "membership", crew.Support.Membership, "role viewer, support: An outage, by the operator");
        var gone = Guid.CreateVersion7();
        await EntryAsync(crew.Alpha.Team, Actor.UserKind, gone, "account recovered", "membership", Guid.CreateVersion7(), "by email");
        await EntryAsync(crew.Alpha.Team, "a kind not known", null, "something new", null, null, null);
        // Ids of bravo's in alpha's details: never named by bravo's people. And an id of alpha's
        // in a detail of no shape known: named, as an id never is.
        await EntryAsync(
            crew.Alpha.Team,
            Actor.OperatorKind,
            null,
            "membership removed",
            "membership",
            Guid.CreateVersion7(),
            $"user {crew.Bravo.User}, role driver, guardian's consent 2026-12-01 10:00:00+00, confirmed by {crew.Bravo.Person}"
        );
        await EntryAsync(crew.Alpha.Team, Actor.OperatorKind, null, "something else", null, null, $"about {crew.Bravo.Person}, {crew.Driver.User} and {owner}");
        await using (var readers = cluster.As(TestCluster.Reader, errorDetail: true))
        await using (var reader = await readers.OpenConnectionAsync(Cancel))
        {
            await World.EnterAsReaderAsync(reader, crew.Alpha.Team, Cancel, "Looking at the team's laps");
        }

        // The viewer removed: the membership is gone, and the entry names its person, who stays.
        await HandAsync("delete from team.membership where id = @id", ("id", crew.Viewer.Membership));

        // Bravo's entries, with alpha's ids: a statement that lost its team would show them.
        var alphas = await Look<Guid[]>("select array_agg(id) from team.audit_outbox where team_id = @team", ("team", crew.Alpha.Team));
        foreach (var id in alphas)
        {
            await EntryAsync(crew.Bravo.Team, Actor.OperatorKind, null, "bravo's own", "team", crew.Bravo.Team, "Bravo's secret", id);
        }

        var read = await site.PostAsync(SignInApi.ReadAuditLogPath, Body(await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team)));

        Assert.Equal((HttpStatusCode.OK, true), (read.Status, read.NoStore));
        Assert.Equal(["entries", "more"], read.Json.EnumerateObject().Select(member => member.Name));
        Assert.False(read.Json.GetProperty("more").GetBoolean());
        var entries = Entries(read);
        Assert.All(
            entries,
            entry => Assert.Equal(["id", "at", "actorKind", "actorName", "action", "target", "details"], entry.EnumerateObject().Select(member => member.Name))
        );
        Assert.Equal(
            [
                "membership removed | database role - | Val Viewer | member:Val Viewer / role:viewer",
                "support reader entered | support reader - | - | why:Looking at the team's laps",
                "something else | operator - | - | other:about an id, Dan Driver and Owner of alpha",
                "membership removed | operator - | - | member:(none) / role:driver / guardian's consent:(a time) / confirmed by:(none)",
                "something new | a kind not known - | - | -",
                "account recovered | user - | - | text:by email",
                "membership made | operator - | Inferno Racing support (Sam) | role:viewer / support:An outage / by the operator",
                "address changed | user Dan Driver | Dan Driver | text:from old@example.com to new@example.com",
                "invitation made | person Owner of alpha | Pat Invited | role:engineer",
                "membership changed | database role - | Inferno Racing support (Sam) | member:Inferno Racing support (Sam) / role:viewer / until:(a time) / support:Looking into a report from the team",
                "membership made | database role - | Inferno Racing support (Sam) | member:Inferno Racing support (Sam) / role:viewer",
                "membership made | database role - | Val Viewer | member:Val Viewer / role:viewer",
                "membership made | database role - | Dan Driver | member:Dan Driver / role:driver",
                "membership made | database role - | Eve Engineer | member:Eve Engineer / role:engineer",
                "membership made | database role - | Ada Admin | member:Ada Admin / role:admin",
            ],
            entries.Take(15).Select(Line)
        );
        Assert.Equal(alphas.Length, entries.Count);
        var ids = entries.Select(entry => entry.GetProperty("id").GetGuid()).ToList();
        Assert.Equal(ids.OrderByDescending(id => id.ToString("D"), StringComparer.Ordinal), ids);
        // The oldest two: the owner's membership, made by their own account as they enrolled, and
        // before it the team, made by the operator.
        Assert.Equal(
            ["membership made | user Owner of alpha | Owner of alpha", "team made | operator - | -"],
            entries[^2..].Select(Line).Select(line => line[..line.LastIndexOf(" |", StringComparison.Ordinal)])
        );
        Assert.All(entries, entry => Assert.True(entry.GetProperty("at").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddMinutes(-10)));
        foreach (var hidden in new[] { "Bravo", "bravo", TestCluster.Reader, "database role " })
        {
            Assert.DoesNotContain(hidden, read.Body, StringComparison.Ordinal);
        }

        // No id but each entry's own is answered: every one in a detail is a name, or not shown.
        Assert.Empty(AnId().Matches(read.Json.GetProperty("entries").EnumerateArray().Aggregate(read.Body, (body, entry) => body.Replace(entry.GetProperty("id").GetString()!, "", StringComparison.Ordinal))));

        var byTheAdmin = await site.PostAsync(SignInApi.ReadAuditLogPath, Body(await PlantedPassAsync(crew.Admin.User, crew.Alpha.Team)));
        Assert.Equal(HttpStatusCode.OK, byTheAdmin.Status);
        Assert.Equal(read.Json.GetProperty("entries").GetRawText(), byTheAdmin.Json.GetProperty("entries").GetRawText());
    }

    /// <summary>
    /// The log is read a page at a time: the newest page, then each page after the last entry of
    /// the one before, until a page says there is no older one. Every entry comes once, in order.
    /// </summary>
    [Fact]
    public async Task TheLogIsReadAPageAtATimeAfterTheLastEntryShown()
    {
        var crew = await CrewAsync();
        await using var site = new SignInSite(cluster);
        await HandAsync(
            "insert into team.audit_outbox (team_id, actor_kind, action, detail) select @team, 'operator', 'planted', 'entry ' || n from generate_series(1, 120) n",
            ("team", crew.Alpha.Team)
        );
        var all = await Look<Guid[]>("select array_agg(id order by id desc) from team.audit_outbox where team_id = @team", ("team", crew.Alpha.Team));
        var pass = await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team);

        var pages = new List<(int Count, bool More)>();
        var seen = new List<Guid>();
        Guid? before = null;
        do
        {
            var read = await site.PostAsync(SignInApi.ReadAuditLogPath, Body(pass, before));
            Assert.Equal(HttpStatusCode.OK, read.Status);
            var entries = Entries(read);
            seen.AddRange(entries.Select(entry => entry.GetProperty("id").GetGuid()));
            pages.Add((entries.Count, read.Json.GetProperty("more").GetBoolean()));
            before = seen[^1];
        } while (pages[^1].More);

        Assert.Equal(all, seen);
        Assert.Equal([(50, true), (50, true), (all.Length - 100, false)], pages);
        Assert.Equal(SignInDatabase.AuditPageSize, 50);
        Assert.Contains($"limit {SignInDatabase.AuditPageSize + 1}", SignInSql.AuditLog.Text, StringComparison.Ordinal);

        var past = await site.PostAsync(SignInApi.ReadAuditLogPath, Body(pass, all[^1]));
        Assert.Equal((0, false), (Entries(past).Count, past.Json.GetProperty("more").GetBoolean()));
    }

    /// <summary>
    /// What is refused, alike and with the one answer that says nothing of why, its reason in the
    /// log: an engineer, a driver, a viewer, a support membership; the pass of a team where the
    /// account is a driver, though it owns another; an account's pass, an expired pass, one that
    /// names nothing; an owner whose person was removed or whose membership ended after the pass was
    /// given; a team no longer active; and a body that is not the route's.
    /// </summary>
    [Fact]
    public async Task EveryoneElseIsRefusedAlike()
    {
        var crew = await CrewAsync();
        await using var site = new SignInSite(cluster);
        await World.JoinAsync(cluster, crew.Bravo.Team, crew.Alpha.User, "Owner of alpha", "driver", Cancel);
        var (engineer, driver, viewer, support) = (
            await PlantedPassAsync(crew.Engineer.User, crew.Alpha.Team),
            await PlantedPassAsync(crew.Driver.User, crew.Alpha.Team),
            await PlantedPassAsync(crew.Viewer.User, crew.Alpha.Team),
            await PlantedPassAsync(crew.Support.User, crew.Alpha.Team)
        );
        var (account, expired, bravos) = (
            await PlantedPassAsync(crew.Alpha.User, null),
            await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team, "-1 second"),
            await PlantedPassAsync(crew.Alpha.User, crew.Bravo.Team)
        );
        var (admin, owner) = (await PlantedPassAsync(crew.Admin.User, crew.Alpha.Team), await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team));
        var ended = await World.AddMemberAsync(cluster, crew.Alpha, "Ed Ended", "admin", Cancel);
        var endedPass = await PlantedPassAsync(ended.User, crew.Alpha.Team);
        await HandAsync("update team.person set removed_at = now() where id = @person", ("person", await PersonOfAsync(crew.Admin.Membership)));
        await HandAsync("update team.membership set ends_at = now() - interval '1 second' where id = @id", ("id", ended.Membership));

        async Task<Answer> RefusedAsync(string body, string why)
        {
            var mark = site.Log.Lines.Count;
            var answer = await site.PostAsync(SignInApi.ReadAuditLogPath, body);
            Assert.Equal([$"Warning: A sign-in step was refused at audit log read: {why}."], site.Log.Since(mark));
            return answer;
        }

        static string Is(string role) => $"the account is {role} in the pass's team, for whom the audit log does not open";
        const string NotATeamPass = "the pass is not a team's pass that is unexpired";
        const string NoMember = "the account has no live membership of the pass's team";
        List<Answer> refused =
        [
            await RefusedAsync(Body(engineer), Is("engineer")),
            await RefusedAsync(Body(driver), Is("driver")),
            await RefusedAsync(Body(viewer), Is("viewer")),
            await RefusedAsync(Body(support), Is("viewer")),
            await RefusedAsync(Body(bravos), Is("driver")),
            await RefusedAsync(Body(account), NotATeamPass),
            await RefusedAsync(Body(expired), NotATeamPass),
            await RefusedAsync(Body(Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32))), NotATeamPass),
            await RefusedAsync(Body(admin), NoMember),
            await RefusedAsync(Body(endedPass), NoMember),
            await RefusedAsync(Body("abc"), "the pass is not 32 bytes in base64url"),
            await RefusedAsync(new JsonObject { ["pass"] = owner }.ToJsonString(), "the body is not the route's JSON"),
            await RefusedAsync($$"""{"pass":"{{owner}}","before":null,"team":"{{crew.Bravo.Team}}"}""", "the body is not the route's JSON"),
            await RefusedAsync($$"""{"pass":"{{owner}}","before":"not an id"}""", "the body is not the route's JSON"),
        ];
        await HandAsync("update operator.team set status = 'suspended' where id = @team", ("team", crew.Alpha.Team));
        refused.Add(await RefusedAsync(Body(owner), NoMember));

        Assert.All(refused, answer => Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody, true), (answer.Status, answer.Body, answer.NoStore)));
    }

    /// <summary>
    /// The statements hold the reader's role themselves, whatever the step does: sent by the sign-in
    /// service for an account that is no live owner or admin of the active team, the log's and the
    /// names' answer no row.
    /// </summary>
    [Fact]
    public async Task TheStatementAnswersNoRowToAnAccountThatIsNoOwnerOrAdminOfTheActiveTeam()
    {
        var crew = await CrewAsync();
        var ended = await World.AddMemberAsync(cluster, crew.Alpha, "Ed Ended", "admin", Cancel);
        var removed = await World.AddMemberAsync(cluster, crew.Alpha, "Rob Removed", "admin", Cancel);
        await HandAsync("update team.membership set ends_at = now() - interval '1 second' where id = @id", ("id", ended.Membership));
        await HandAsync("update team.person set removed_at = now() where id = @person", ("person", await PersonOfAsync(removed.Membership)));
        await using var database = cluster.Service(TestCluster.Logins.SignIn);

        async Task<int> CountAsync(Guid team, Guid user) =>
            (await database.InTransactionAsync(
                SignInDatabase.Role,
                async transaction =>
                {
                    var entries = await transaction.ReadAsync(SignInSql.AuditLog, new AuditPageAt(team, user, null));
                    var names = await transaction.ReadAsync(SignInSql.AuditNames, new AuditNamesAt(team, user, [crew.Alpha.Person, crew.Alpha.User]));
                    Assert.Equal(entries.Count > 0 ? 2 : 0, names.Count);
                    return entries;
                },
                Cancel
            )).Count;

        Assert.Equal(
            [("owner", true), ("admin", true), ("engineer", false), ("driver", false), ("viewer", false), ("support", false), ("ended", false), ("removed", false), ("bravo's owner", false)],
            new (string, bool)[]
            {
                ("owner", await CountAsync(crew.Alpha.Team, crew.Alpha.User) > 0),
                ("admin", await CountAsync(crew.Alpha.Team, crew.Admin.User) > 0),
                ("engineer", await CountAsync(crew.Alpha.Team, crew.Engineer.User) > 0),
                ("driver", await CountAsync(crew.Alpha.Team, crew.Driver.User) > 0),
                ("viewer", await CountAsync(crew.Alpha.Team, crew.Viewer.User) > 0),
                ("support", await CountAsync(crew.Alpha.Team, crew.Support.User) > 0),
                ("ended", await CountAsync(crew.Alpha.Team, ended.User) > 0),
                ("removed", await CountAsync(crew.Alpha.Team, removed.User) > 0),
                ("bravo's owner", await CountAsync(crew.Alpha.Team, crew.Bravo.User) > 0),
            }
        );

        await HandAsync("update operator.team set status = 'suspended' where id = @team", ("team", crew.Alpha.Team));
        Assert.Equal(0, await CountAsync(crew.Alpha.Team, crew.Alpha.User));
    }
}
