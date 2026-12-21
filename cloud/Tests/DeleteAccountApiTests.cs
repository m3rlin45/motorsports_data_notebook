using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using InfernoCloud.SignIn;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// Deleting an account through the sign-in service's route (#434 B8; #443 K8; #433, rulings 100
/// and 104; slice 6), the one step that cannot be undone: every row of every table read before and
/// after, and what changed held to exactly what the deletion says, beside a second account that is
/// a member of the same teams and whose every row is unchanged; the refusal of an account that owns
/// a team, which changes nothing; and every other refusal, alike, changing nothing either.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class DeleteAccountApiTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static string Body(string pass, string address, string confirmation = SignInApi.AccountDeletionWord) =>
        new JsonObject { ["pass"] = pass, ["address"] = address, ["confirmation"] = confirmation }.ToJsonString();

    private Task<string> AddressAsync(Guid user) => Look<string>("select email from account.user_account where id = @id", ("id", user));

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

    /// <summary>
    /// Every row of every table of ours (every schema but the database's own), each as the JSON of
    /// the whole row, by table: what the tests compare before and after.
    /// </summary>
    private Task<Dictionary<string, HashSet<string>>> EveryRowAsync() => EveryRowAsync(cluster);

    /// <inheritdoc cref="EveryRowAsync()"/>
    internal static async Task<Dictionary<string, HashSet<string>>> EveryRowAsync(TestCluster cluster)
    {
        await using var source = cluster.AsSuperuser();
        await using var look = await source.OpenConnectionAsync(Cancel);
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
    internal static List<(string Table, JsonObject Row)> Missing(Dictionary<string, HashSet<string>> from, Dictionary<string, HashSet<string>> to) =>
        [.. from.SelectMany(table => table.Value.Except(to[table.Key]).Select(row => (table.Key, JsonNode.Parse(row)!.AsObject())))];

    /// <summary>A pass planted in the database, the account's or a team's: the token the page would hold, made <paramref name="ago"/> before now.</summary>
    private async Task<string> PlantedPassAsync(Guid user, Guid? team = null, string ago = "0 seconds", string lasts = "5 minutes")
    {
        var pass = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        await HandAsync(
            """
            insert into account.page_pass (user_id, team_id, pass_hash, created_at, expires_at)
            values (@user, @team, @hash, now() - cast(@ago as interval), now() - cast(@ago as interval) + cast(@lasts as interval))
            """,
            ("user", user),
            ("team", team is { } given ? given : (object)DBNull.Value),
            ("hash", SHA256.HashData(Base64Url.DecodeFromChars(pass))),
            ("ago", ago),
            ("lasts", lasts)
        );
        return pass;
    }

    /// <summary>
    /// What hangs on an account, planted: a passkey, its account's pass and a pass for each team,
    /// a code for each team, a sign-in to each team (with its last use), an event, a recovery
    /// under way with its ceremony, and a change of address asked for.
    /// </summary>
    private async Task PlantAccountsRowsAsync(Guid user, params Guid[] teams)
    {
        var recovery = Guid.CreateVersion7();
        await HandAsync(
            """
            insert into account.credential (user_id, place, credential_id, public_key, sign_count, is_backup_eligible, transports)
            values (@user, 1, @credential, @key, 3, true, '{internal}');
            insert into account.user_security_event (user_id, kind, detail) values (@user, 'passkey used', null);
            insert into account.recovery (id, user_id, token_hash, expires_at) values (@recovery, @user, @recoveryHash, now() + interval '30 minutes');
            insert into account.webauthn_ceremony (kind, state, recovery_id, expires_at) values ('recovery', 'recovery state', @recovery, now() + interval '5 minutes');
            insert into account.address_change (user_id, new_email, token_hash, expires_at) values (@user, 'new-' || @user || '@example.com', @changeHash, now() + interval '30 minutes');
            """,
            ("user", user),
            ("credential", RandomNumberGenerator.GetBytes(16)),
            ("key", RandomNumberGenerator.GetBytes(77)),
            ("recovery", recovery),
            ("recoveryHash", World.MadeUp()),
            ("changeHash", World.MadeUp())
        );
        await PlantedPassAsync(user);
        foreach (var team in teams)
        {
            await PlantedPassAsync(user, team);
            await HandAsync(
                "insert into account.auth_code (user_id, team_id, client, code_hash, pkce_challenge, expires_at) values (@user, @team, 'web', @hash, @hash, now() + interval '1 minute')",
                ("user", user),
                ("team", team),
                ("hash", World.MadeUp())
            );
            await World.SignInAsync(cluster, team, user, Cancel);
        }
    }

    private Task<Guid> PersonOfAsync(Guid membership) =>
        Look<Guid>("select person_id from team.membership where id = @membership", ("membership", membership));

    /// <summary>An invitation planted in the team, by the person given, pending unless told otherwise: its id.</summary>
    private async Task<Guid> InvitationAsync(Guid team, Guid by, string state = "pending", Guid? person = null, string? address = null)
    {
        var id = Guid.CreateVersion7();
        await HandAsync(
            $"""
            insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at, accepted_at, revoked_at)
            values (
                @team, @id, {(state == "accepted" ? "null" : "@email")}, 'driver', @person, @by, @hash,
                now() + {(state == "expired" ? "interval '-1 minute'" : "interval '7 days'")},
                {(state == "accepted" ? "now()" : "null")},
                {(state == "revoked" ? "now()" : "null")}
            )
            """,
            ("team", team),
            ("id", id),
            ("email", address ?? $"invited-{id:N}@example.com"),
            ("person", person is { } named ? named : (object)DBNull.Value),
            ("by", by),
            ("hash", World.MadeUp())
        );
        return id;
    }

    /// <summary>Whether the guard admits a request with the sign-in's token.</summary>
    private async Task<bool> AdmittedAsync(byte[] hash)
    {
        try
        {
            await World.AsServerAsync(cluster, hash, connection => connection.ScalarAsync<Guid>("select guard.team_id()", Cancel), Cancel);
            return true;
        }
        catch (PostgresException refused) when (refused.SqlState == "28000")
        {
            return false;
        }
    }

    private static string? Text(JsonObject row, string column) => row[column] is { } value ? value.ToString() : null;

    /// <summary>
    /// An account that is a driver of alpha and an admin of bravo deletes itself, with a fresh pass.
    /// Every table is read before and after. What went is exactly: its account row; every row of
    /// the account schema that is its (passkey, sign-ins and their last uses, passes, codes, event,
    /// recovery and the recovery's ceremony, change of address); its two memberships; and the one version of the
    /// pending invitation its person in bravo made. What came is exactly: that invitation again,
    /// revoked and nothing else changed (its address kept); each team's audit row of its
    /// membership removed, and bravo's of the invitation revoked, all naming the account as who
    /// acted, and the address in none. Everything else is as it was, the other account's every row
    /// with it, which is a member of both teams too, and the people, the invitation to the
    /// deleted account's address, and its invitations that were not pending. Its sign-ins' last uses,
    /// which have no key to the account, go with it. Its sign-in to alpha is no longer admitted.
    /// </summary>
    [Fact]
    public async Task AnAccountDeletesItselfAndNothingElseChanges()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var dee = await World.AddMemberAsync(cluster, alpha, "Dee Delete", "driver", Cancel);
        var deeInBravo = await World.JoinAsync(cluster, bravo.Team, dee.User, "Dee Delete", "admin", Cancel);
        var eve = await World.AddMemberAsync(cluster, alpha, "Eve Stays", "engineer", Cancel);
        var eveInBravo = await World.JoinAsync(cluster, bravo.Team, eve.User, "Eve Stays", "admin", Cancel);
        await PlantAccountsRowsAsync(dee.User, alpha.Team, bravo.Team);
        await PlantAccountsRowsAsync(eve.User, alpha.Team, bravo.Team);
        var deesSignIn = await World.SignInAsync(cluster, alpha.Team, dee.User, Cancel);
        var (deeAlpha, deeBravo) = (await PersonOfAsync(dee.Membership), await PersonOfAsync(deeInBravo));
        var pending = await InvitationAsync(bravo.Team, deeBravo);
        await InvitationAsync(bravo.Team, deeBravo, "accepted");
        await InvitationAsync(bravo.Team, deeBravo, "revoked");
        await InvitationAsync(bravo.Team, deeBravo, "expired");
        await InvitationAsync(bravo.Team, await PersonOfAsync(eveInBravo));
        var deesAddress = await AddressAsync(dee.User);
        await InvitationAsync(alpha.Team, alpha.Person, address: deesAddress);
        await InvitationAsync(alpha.Team, alpha.Person, person: deeAlpha);
        var pass = await PlantedPassAsync(dee.User);
        Assert.True(await AdmittedAsync(deesSignIn));
        var before = await EveryRowAsync();

        var mark = site.Log.Lines.Count;
        var deleted = await site.PostAsync(SignInApi.DeleteAccountPath, Body(pass, deesAddress));

        Assert.Equal((HttpStatusCode.OK, """{"deleted":true,"ownsTeam":false}""", true), (deleted.Status, deleted.Body, deleted.NoStore));
        Assert.Equal([$"Information: Account {dee.User} was deleted: 2 memberships removed, 1 invitations revoked."], site.Log.Since(mark));
        var after = await EveryRowAsync();
        var (gone, came) = (Missing(before, after), Missing(after, before));
        var deesSignIns = before["account.sign_in"].Select(row => JsonNode.Parse(row)!.AsObject()).Where(row => Text(row, "user_id") == dee.User.ToString()).Select(row => Text(row, "id")).ToHashSet();
        var deesRecoveries = before["account.recovery"].Select(row => JsonNode.Parse(row)!.AsObject()).Where(row => Text(row, "user_id") == dee.User.ToString()).Select(row => Text(row, "id")).ToHashSet();

        bool Goes(string table, JsonObject row) =>
            (table, Text(row, "user_id") == dee.User.ToString()) switch
            {
                ("account.user_account", _) => Text(row, "id") == dee.User.ToString(),
                ("account.webauthn_ceremony", _) => deesRecoveries.Contains(Text(row, "recovery_id") ?? ""),
                ("account.sign_in_use", _) => deesSignIns.Contains(Text(row, "sign_in_id") ?? ""),
                (_, true) when table.StartsWith("account.", StringComparison.Ordinal) => true,
                ("team.membership", true) => true,
                ("team.invitation", _) => Text(row, "id") == pending.ToString(),
                _ => false,
            };

        var shouldGo = before.SelectMany(table => table.Value.Select(row => (table.Key, Row: JsonNode.Parse(row)!.AsObject()))).Where(each => Goes(each.Key, each.Row));
        Assert.Equal(
            shouldGo.Select(each => $"{each.Key} {each.Row.ToJsonString()}").Order(StringComparer.Ordinal),
            gone.Select(each => $"{each.Table} {each.Row.ToJsonString()}").Order(StringComparer.Ordinal)
        );
        Assert.Equal(
            [
                "account.address_change",
                "account.auth_code",
                "account.auth_code",
                "account.credential",
                "account.page_pass",
                "account.page_pass",
                "account.page_pass",
                "account.page_pass",
                "account.recovery",
                "account.sign_in",
                "account.sign_in",
                "account.sign_in",
                "account.sign_in_use",
                "account.sign_in_use",
                "account.sign_in_use",
                "account.user_account",
                "account.user_security_event",
                "account.webauthn_ceremony",
                "team.invitation",
                "team.membership",
                "team.membership",
            ],
            gone.Select(each => each.Table).Order(StringComparer.Ordinal)
        );

        // What came: the invitation revoked and nothing else of it changed, and the audit rows.
        var revoked = Assert.Single(came, each => each.Table == "team.invitation").Row;
        var was = Assert.Single(gone, each => each.Table == "team.invitation").Row;
        Assert.NotNull(Text(revoked, "revoked_at"));
        revoked.Remove("revoked_at");
        was.Remove("revoked_at");
        Assert.Equal(was.ToJsonString(), revoked.ToJsonString());
        Assert.Equal(
            [
                $"{alpha.Team} user {dee.User}: membership removed membership {dee.Membership}, user {dee.User}, person {deeAlpha}, role driver",
                $"{bravo.Team} user {dee.User}: invitation revoked invitation {pending}, role driver",
                $"{bravo.Team} user {dee.User}: membership removed membership {deeInBravo}, user {dee.User}, person {deeBravo}, role admin",
            ],
            came.Where(each => each.Table == "team.audit_outbox")
                .Select(each =>
                    $"{Text(each.Row, "team_id")} {Text(each.Row, "actor_kind")} {Text(each.Row, "actor_id")}: {Text(each.Row, "action")} {Text(each.Row, "target_kind")} {Text(each.Row, "target_id")}, {Text(each.Row, "detail")}"
                )
                .Order(StringComparer.Ordinal)
        );
        Assert.Equal(["team.audit_outbox", "team.audit_outbox", "team.audit_outbox", "team.invitation"], came.Select(each => each.Table).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(came, each => each.Row.ToJsonString().Contains("@", StringComparison.Ordinal) && each.Table == "team.audit_outbox");

        // Said plainly: the people stay, and no sign-in's last use is left without its sign-in.
        Assert.Equal(2L, await Look<long>("select count(*) from team.person where id = any(@ids)", ("ids", new[] { deeAlpha, deeBravo })));
        Assert.Equal(
            0L,
            await Look<long>("select count(*) from account.sign_in_use u where not exists (select from account.sign_in s where s.id = u.sign_in_id)")
        );
        Assert.False(await AdmittedAsync(deesSignIn));
        Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsync(SignInApi.DeleteAccountPath, Body(pass, deesAddress))).Status);
    }

    /// <summary>
    /// An account that owns a team (alpha's owner, a driver of bravo too) is answered that it owns a
    /// team and is not deleted: every row of every table is as it was, its membership of bravo
    /// and the invitation it made included. The page then says to hand the team over first.
    /// </summary>
    [Fact]
    public async Task AnAccountThatOwnsATeamIsNotDeletedAndNothingChanges()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var inBravo = await World.JoinAsync(cluster, bravo.Team, alpha.User, "Ada Owner", "admin", Cancel);
        await InvitationAsync(bravo.Team, await PersonOfAsync(inBravo));
        await InvitationAsync(alpha.Team, alpha.Person);
        var pass = await PlantedPassAsync(alpha.User);
        var before = await EveryRowAsync();

        var mark = site.Log.Lines.Count;
        var answer = await site.PostAsync(SignInApi.DeleteAccountPath, Body(pass, await AddressAsync(alpha.User)));

        Assert.Equal((HttpStatusCode.OK, """{"deleted":false,"ownsTeam":true}"""), (answer.Status, answer.Body));
        Assert.Equal([$"Information: Account {alpha.User} was not deleted: it owns a team."], site.Log.Since(mark));
        var after = await EveryRowAsync();
        Assert.Empty(Missing(before, after));
        Assert.Empty(Missing(after, before));
    }

    /// <summary>
    /// Refused alike, with the one answer, its reason in the log, and every row of every table as
    /// it was: a pass made more than two minutes before (deleting takes the passkey again), a
    /// team's pass, an expired pass, a word that is not the one asked for, a body that is not the
    /// route's, an address that is no address or not the account's, a pass that is no pass, and a
    /// pass that names no account.
    /// </summary>
    [Fact]
    public async Task EveryOtherDeletionIsRefusedAlikeAndChangesNothing()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var dee = await World.AddMemberAsync(cluster, alpha, "Dee Delete", "driver", Cancel);
        await PlantAccountsRowsAsync(dee.User, alpha.Team);
        var fresh = await PlantedPassAsync(dee.User);
        var address = await AddressAsync(dee.User);
        (string What, string Body, string Why)[] refusals =
        [
            ("a pass made three minutes before", Body(await PlantedPassAsync(dee.User, ago: "3 minutes"), address), "the pass was not made within the last two minutes"),
            ("a team's pass", Body(await PlantedPassAsync(dee.User, alpha.Team), address), "the pass is not an account's pass that is unexpired"),
            // Made now, but ending as a pass whose passkey was used three minutes ago: what the time
            // left says, which is what a team's pass, made later than its passkey, says too.
            ("a pass with less than three minutes left", Body(await PlantedPassAsync(dee.User, lasts: "2 minutes 59 seconds"), address), "the pass was not made within the last two minutes"),
            ("an expired pass", Body(await PlantedPassAsync(dee.User, lasts: "-1 second"), address), "the pass is not an account's pass that is unexpired"),
            ("the word capitalised", Body(fresh, address, "Delete"), "the word typed is not the one the page asks for"),
            ("the word with a space", Body(fresh, address, "delete "), "the word typed is not the one the page asks for"),
            ("no word", Body(fresh, address, ""), "the word typed is not the one the page asks for"),
            ("no confirmation at all", new JsonObject { ["pass"] = fresh, ["address"] = address }.ToJsonString(), "the body is not the route's JSON"),
            ("no address at all", new JsonObject { ["pass"] = fresh, ["confirmation"] = "delete" }.ToJsonString(), "the body is not the route's JSON"),
            ("an address that is no address", Body(fresh, "not an address"), "the address the page showed is not an address"),
            ("another address", Body(fresh, "someone-else@example.com"), "the address the page showed is not the account's"),
            ("a pass that is no pass", Body("not-a-pass", address), "the pass is not 32 bytes in base64url"),
            ("a pass of no account", Body(Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)), address), "the pass is not an account's pass that is unexpired"),
        ];
        var before = await EveryRowAsync();

        foreach (var (what, body, why) in refusals)
        {
            var mark = site.Log.Lines.Count;
            var answer = await site.PostAsync(SignInApi.DeleteAccountPath, body);
            Assert.True(answer.Status == HttpStatusCode.BadRequest, $"{what}: {answer.Status}");
            Assert.Equal(Answer.RefusedBody, answer.Body);
            Assert.True(
                site.Log.Since(mark).Any(line => line.Contains("account delete", StringComparison.Ordinal) && line.Contains(why, StringComparison.Ordinal)),
                $"{what}: the log has no refusal for {why}: {string.Join(" | ", site.Log.Since(mark))}"
            );
        }

        var after = await EveryRowAsync();
        Assert.Empty(Missing(before, after));
        Assert.Empty(Missing(after, before));
    }

    /// <summary>
    /// The address the page showed must be the account's as it is now. A fresh pass of a second
    /// account (its passkey offered on a shared device) sent with the first account's address
    /// deletes nothing, nor does the first account's own fresh pass once its address has changed
    /// since the page read it; every row of every table is as it was, and no log line names an
    /// address. With the address as it is now, the same pass deletes the account.
    /// </summary>
    [Fact]
    public async Task OnlyTheAccountThePageShowedIsDeleted()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var dee = await World.AddMemberAsync(cluster, alpha, "Dee Delete", "driver", Cancel);
        var eve = await World.AddMemberAsync(cluster, alpha, "Eve Stays", "driver", Cancel);
        var (deesAddress, evesAddress) = (await AddressAsync(dee.User), await AddressAsync(eve.User));
        var (deesPass, evesPass) = (await PlantedPassAsync(dee.User), await PlantedPassAsync(eve.User));

        var before = await EveryRowAsync();
        var mark = site.Log.Lines.Count;
        var other = await site.PostAsync(SignInApi.DeleteAccountPath, Body(evesPass, deesAddress));
        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (other.Status, other.Body));
        var after = await EveryRowAsync();
        Assert.Empty(Missing(before, after));
        Assert.Empty(Missing(after, before));

        await HandAsync("update account.user_account set email = @email where id = @id", ("email", $"moved-{dee.User:N}@example.com"), ("id", dee.User));
        before = await EveryRowAsync();
        var changed = await site.PostAsync(SignInApi.DeleteAccountPath, Body(deesPass, deesAddress));
        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (changed.Status, changed.Body));
        after = await EveryRowAsync();
        Assert.Empty(Missing(before, after));
        Assert.Empty(Missing(after, before));
        var logged = site.Log.Since(mark);
        Assert.Equal(2, logged.Count(line => line.Contains("the address the page showed is not the account's", StringComparison.Ordinal)));
        Assert.DoesNotContain(logged, line => line.Contains('@', StringComparison.Ordinal));

        var deleted = await site.PostAsync(SignInApi.DeleteAccountPath, Body(deesPass, $"moved-{dee.User:N}@example.com"));
        Assert.Equal((HttpStatusCode.OK, """{"deleted":true,"ownsTeam":false}"""), (deleted.Status, deleted.Body));
        Assert.Equal(evesAddress, await AddressAsync(eve.User));
    }
}
