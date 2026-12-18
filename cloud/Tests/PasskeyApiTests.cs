using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using InfernoCloud.Data;
using InfernoCloud.SignIn;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// Several passkeys for one account (#434 B2) through the sign-in service's routes, with the
/// passkey library and software authenticators: a passkey added with its name, which signs in; a
/// passkey named; a passkey removed, which signs in no more and ends every sign-in of the account;
/// the last passkey kept; ten at most, in the lowest free place; and every refusal, each shown to
/// write nothing by every row of every table read before and after.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed partial class PasskeyApiTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>The authenticators' counter, one above the last for every assertion of any of them.</summary>
    private uint count;

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    private Task<Dictionary<string, HashSet<string>>> EveryRowAsync() => DeleteAccountApiTests.EveryRowAsync(cluster);

    /// <summary>Every row of every table as it was before: nothing came and nothing went.</summary>
    private static void Unchanged(Dictionary<string, HashSet<string>> before, Dictionary<string, HashSet<string>> after, string what)
    {
        Assert.True(DeleteAccountApiTests.Missing(before, after).Count == 0, $"{what}: rows went");
        Assert.True(DeleteAccountApiTests.Missing(after, before).Count == 0, $"{what}: rows came");
    }

    private static string Text(JsonObject row, string column) => row[column]?.ToString() ?? "";

    /// <summary>An owner enrolled through the invitation's routes, and the authenticator holding the passkey.</summary>
    private sealed record Owner(Guid Team, Guid Account, string Address, SoftAuthenticator Key);

    private async Task<Owner> EnrolAsync(SignInSite site, string team, string name, string address)
    {
        var token = InvitationLink.NewToken();
        TeamMaking.Made made;
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            made = Assert.IsType<TeamMaking.Made>(
                await new SignInDatabase(database).MakeTeamAsync(
                    new NewTeam(team, name, address, InvitationLink.HashOf(token), DateTimeOffset.UtcNow.AddDays(7)),
                    World.Unmailed,
                    Cancel
                )
            );
        }

        var link = new InvitationLink(made.Team, token);
        var key = new SoftAuthenticator();
        var opened = await site.OpenAsync(link);
        Assert.Equal(HttpStatusCode.OK, (await site.AcceptAsync(link, opened.Ceremony, key.Register(opened.Options, SignInSite.Origin), World.Adult)).Status);
        return new Owner(made.Team, SoftAuthenticator.UserHandleOf(opened.Options), address, key);
    }

    /// <summary>A team made with its owner's invitation not yet accepted: its link.</summary>
    private async Task<InvitationLink> UnacceptedTeamAsync(string team, string name, string address)
    {
        var token = InvitationLink.NewToken();
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var made = Assert.IsType<TeamMaking.Made>(
            await new SignInDatabase(database).MakeTeamAsync(
                new NewTeam(team, name, address, InvitationLink.HashOf(token), DateTimeOffset.UtcNow.AddDays(7)),
                World.Unmailed,
                Cancel
            )
        );
        return new InvitationLink(made.Team, token);
    }

    /// <summary>A sign-in by the routes with the passkey: its answer.</summary>
    private async Task<Answer> SignInAsync(SignInSite site, SoftAuthenticator key)
    {
        var begun = await site.BeginAsync();
        return await site.FinishAsync(begun.Ceremony, key.Assert(begun.Options, SignInSite.Origin, ++count));
    }

    /// <summary>The account's pass a sign-in with the passkey made just now: fresh.</summary>
    private async Task<string> PassAsync(SignInSite site, SoftAuthenticator key)
    {
        var signedIn = await SignInAsync(site, key);
        Assert.Equal(HttpStatusCode.OK, signedIn.Status);
        return signedIn.Json.GetProperty("pass").GetString()!;
    }

    /// <summary>A pass of the account planted, made <paramref name="ago"/> before now, for five minutes: live but not fresh after two.</summary>
    private async Task<string> PlantedPassAsync(Guid user, string ago)
    {
        var pass = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(
            "insert into account.page_pass (user_id, pass_hash, created_at, expires_at) values (@user, @hash, now() - cast(@ago as interval), now() - cast(@ago as interval) + interval '5 minutes')",
            Cancel,
            ("user", user),
            ("hash", SHA256.HashData(Base64Url.DecodeFromChars(pass))),
            ("ago", ago)
        );
        return pass;
    }

    /// <summary>Passkeys planted for the account, in the places given.</summary>
    private async Task PlantPasskeysAsync(Guid user, params int[] places)
    {
        await using var hand = cluster.AsSuperuser();
        foreach (var place in places)
        {
            await hand.RunAsync(
                "insert into account.credential (user_id, place, credential_id, public_key, sign_count, is_backup_eligible) values (@user, @place, @credential, @key, 0, true)",
                Cancel,
                ("user", user),
                ("place", (short)place),
                ("credential", RandomNumberGenerator.GetBytes(16)),
                ("key", RandomNumberGenerator.GetBytes(77))
            );
        }
    }

    private static string BeginBody(string pass, string address, string? name = null) =>
        new JsonObject { ["pass"] = pass, ["address"] = address, ["name"] = name }.ToJsonString();

    private static string FinishBody(string pass, Guid ceremony, string credential, string? name = null) =>
        new JsonObject { ["pass"] = pass, ["ceremony"] = ceremony.ToString("D"), ["credential"] = JsonNode.Parse(credential), ["name"] = name }.ToJsonString();

    private static string RenameBody(string pass, Guid passkey, string name) =>
        new JsonObject { ["pass"] = pass, ["passkey"] = passkey.ToString("D"), ["name"] = name }.ToJsonString();

    private static string RemoveBody(string pass, Guid passkey) => new JsonObject { ["pass"] = pass, ["passkey"] = passkey.ToString("D") }.ToJsonString();

    /// <summary>The account's passkeys, as its page reads them: id and name.</summary>
    private static List<(Guid Id, string? Name)> Listed(JsonElement answer) =>
        [.. answer.GetProperty("passkeys").EnumerateArray().Select(each => (each.GetProperty("id").GetGuid(), each.GetProperty("name").GetString()))];

    /// <summary>A passkey added by the routes with a fresh pass of the passkey given: the new authenticator and the answer.</summary>
    private async Task<(SoftAuthenticator Key, Answer Finished)> AddAsync(SignInSite site, Owner owner, SoftAuthenticator by, string? name = null)
    {
        var pass = await PassAsync(site, by);
        var begun = await site.PostAsync(SignInApi.BeginPasskeyPath, BeginBody(pass, owner.Address, name));
        Assert.Equal(HttpStatusCode.OK, begun.Status);
        var key = new SoftAuthenticator();
        return (key, await site.PostAsync(SignInApi.FinishPasskeyPath, FinishBody(pass, begun.Ceremony, key.Register(begun.Options, SignInSite.Origin), name)));
    }

    /// <summary>
    /// A passkey added the whole way: a fresh pass, a ceremony of its own kind bound to the account
    /// whose options exclude the account's passkey, the new passkey saved in place 2 with the name
    /// trimmed, and the account's event naming it by its id alone. What came is exactly that; the
    /// new passkey signs in, and so does the first. The name is in no line of the log.
    /// </summary>
    [Fact]
    public async Task APasskeyIsAddedWithItsNameAndSignsIn()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var ada = await EnrolAsync(site, "Alpha Racing", "Ada Owner", "ada@example.com");
        var pass = await PassAsync(site, ada.Key);
        var before = await EveryRowAsync();

        var begun = await site.PostAsync(SignInApi.BeginPasskeyPath, BeginBody(pass, ada.Address, "  Spare key "));
        Assert.Equal((HttpStatusCode.OK, true), (begun.Status, begun.NoStore));
        var options = begun.Options;
        Assert.Equal(ada.Account, SoftAuthenticator.UserHandleOf(options));
        Assert.Equal(
            [Base64Url.EncodeToString(ada.Key.CredentialId)],
            options.GetProperty("excludeCredentials").EnumerateArray().Select(each => each.GetProperty("id").GetString())
        );
        Assert.Equal("required", options.GetProperty("authenticatorSelection").GetProperty("userVerification").GetString());
        Assert.Equal(
            $"new passkey, {ada.Account}, none of a team, an invitation or a recovery, unused",
            await Look<string>(
                "select format('%s, %s, %s, %s', kind, user_id, case when team_id is null and invitation_id is null and recovery_id is null then 'none of a team, an invitation or a recovery' end, coalesce(used_at::text, 'unused')) from account.webauthn_ceremony where id = @id",
                ("id", begun.Ceremony)
            )
        );

        var key = new SoftAuthenticator();
        var mark = site.Log.Lines.Count;
        var finished = await site.PostAsync(SignInApi.FinishPasskeyPath, FinishBody(pass, begun.Ceremony, key.Register(begun.Options, SignInSite.Origin), "  Spare key "));
        Assert.Equal((HttpStatusCode.OK, true), (finished.Status, finished.NoStore));
        var listed = Listed(finished.Json);
        Assert.Equal([null, "Spare key"], listed.Select(each => each.Name));
        var added = listed[1].Id;
        var passkeys = finished.Json.GetProperty("passkeys");
        Assert.Equal(JsonValueKind.String, passkeys[0].GetProperty("lastUsedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, passkeys[1].GetProperty("lastUsedAt").ValueKind);
        Assert.Equal([$"Information: Passkey {added} was added to account {ada.Account}, in place 2."], site.Log.Since(mark));

        var after = await EveryRowAsync();
        var (gone, came) = (DeleteAccountApiTests.Missing(before, after), DeleteAccountApiTests.Missing(after, before));
        Assert.Empty(gone);
        Assert.Equal(["account.credential", "account.user_security_event", "account.webauthn_ceremony"], came.Select(each => each.Table).Order(StringComparer.Ordinal));
        var saved = Assert.Single(came, each => each.Table == "account.credential").Row;
        Assert.Equal(
            (added.ToString(), ada.Account.ToString(), "2", "Spare key", "\\x" + Convert.ToHexStringLower(key.CredentialId)),
            (Text(saved, "id"), Text(saved, "user_id"), Text(saved, "place"), Text(saved, "label"), Text(saved, "credential_id"))
        );
        var recorded = Assert.Single(came, each => each.Table == "account.user_security_event").Row;
        Assert.Equal(("passkey added", $"passkey {added}"), (Text(recorded, "kind"), Text(recorded, "detail")));
        Assert.NotEqual("", Text(Assert.Single(came, each => each.Table == "account.webauthn_ceremony").Row, "used_at"));

        // The ceremony is spent, the new passkey signs in, and so does the first.
        var again = await site.PostAsync(SignInApi.FinishPasskeyPath, FinishBody(pass, begun.Ceremony, new SoftAuthenticator().Register(begun.Options, SignInSite.Origin)));
        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (again.Status, again.Body));
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(site, key)).Status);
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(site, ada.Key)).Status);

        // The account's page lists both, the new one by its name.
        var read = await site.PostAsync(SignInApi.ReadAccountPath, new JsonObject { ["pass"] = pass }.ToJsonString());
        Assert.Equal([(listed[0].Id, null), (added, "Spare key")], Listed(read.Json));
        Assert.DoesNotContain(site.Log.Lines, line => line.Contains("Spare key", StringComparison.Ordinal));
    }

    /// <summary>
    /// A name is trimmed, 1 to 60 characters (a character being what the eye counts, so 60 keys of
    /// two UTF-16 units each), and has no control or format character; it is kept as text, markup and all. A
    /// passkey is named with a live pass of the account, not a fresh one. Naming writes the name
    /// and nothing else: no event. Each name refused, and another account's passkey, write
    /// nothing; no name is in the log.
    /// </summary>
    [Fact]
    public async Task APasskeyIsNamedWithALivePassAndTheNameHeldToItsRules()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var ada = await EnrolAsync(site, "Alpha Racing", "Ada Owner", "ada@example.com");
        var eve = await EnrolAsync(site, "Bravo Racing", "Eve Other", "eve@example.com");
        var (_, finished) = await AddAsync(site, ada, ada.Key, "   ");
        var (first, second) = (Listed(finished.Json)[0].Id, Listed(finished.Json)[1].Id);
        Assert.Null(Listed(finished.Json)[1].Name);
        var evesPasskey = await Look<Guid>("select id from account.credential where user_id = @user", ("user", eve.Account));
        var live = await PlantedPassAsync(ada.Account, "3 minutes");

        var keys = string.Concat(Enumerable.Repeat(char.ConvertFromUtf32(0x1F511), 60));
        foreach (var (typed, kept) in new[] { (" Desk <b>key</b> ", "Desk <b>key</b>"), (keys, keys), (new string('x', 60), new string('x', 60)) })
        {
            var before = await EveryRowAsync();
            var renamed = await site.PostAsync(SignInApi.RenamePasskeyPath, RenameBody(live, second, typed));
            Assert.Equal(HttpStatusCode.OK, renamed.Status);
            Assert.Equal([(first, null), (second, kept)], Listed(renamed.Json));
            var after = await EveryRowAsync();
            var came = Assert.Single(DeleteAccountApiTests.Missing(after, before));
            Assert.Equal(("account.credential", kept), (came.Table, Text(came.Row, "label")));
        }

        var named = await EveryRowAsync();
        var control = char.ConvertFromUtf32(0x85);
        foreach (var (pass, passkey, typed) in new[]
        {
            (live, second, new string('x', 61)),
            (live, second, keys + "x"),
            (live, second, "Desk\nkey"),
            (live, second, "Desk" + control + "key"),
            (live, second, "   "),
            (live, second, ""),
            (live, evesPasskey, "Mine now"),
            (live, Guid.CreateVersion7(), "Nobody's"),
            (await PlantedPassAsync(ada.Account, "6 minutes"), second, "Too late"),
        })
        {
            var refused = await site.PostAsync(SignInApi.RenamePasskeyPath, RenameBody(pass, passkey, typed));
            Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (refused.Status, refused.Body));
        }

        foreach (var point in Unseen)
        {
            var refused = await site.PostAsync(SignInApi.RenamePasskeyPath, RenameBody(live, second, "Desk" + char.ConvertFromUtf32(point) + "key"));
            Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (refused.Status, refused.Body));
        }

        var expired = await EveryRowAsync();
        expired["account.page_pass"].RemoveWhere(row => !named["account.page_pass"].Contains(row));
        Unchanged(named, expired, "a name refused");
        Assert.Equal(1L, await Look<long>("select count(*) from account.user_security_event where user_id = @user and kind in ('passkey added', 'passkey removed')", ("user", ada.Account)));
        Assert.DoesNotContain(
            site.Log.Lines,
            line => line.Contains("Desk", StringComparison.Ordinal) || line.Contains("Mine now", StringComparison.Ordinal) || line.Contains(keys[..2], StringComparison.Ordinal)
        );
    }

    /// <summary>
    /// Characters a name may not hold that the eye does not see, which the page refuses too
    /// (account.test.mjs): a zero-width space, a mark that turns text round, a byte order mark,
    /// and a tag.
    /// </summary>
    private static readonly int[] Unseen = [0x200B, 0x202E, 0xFEFF, 0xE0041];

    /// <summary>
    /// The characters a name may not hold, as the server holds them (<see cref="PasskeyNames.Kept"/>:
    /// control and format characters) and as the database does (0009's check, by ranges of code
    /// points, the whole check read back from the catalog and asked of a name "a", the character,
    /// "b"): over every code point, the same. Each of <see cref="Unseen"/> is among them, and written
    /// in a passkey's name by hand is refused by the check itself.
    /// </summary>
    [Fact]
    public async Task TheServerAndTheDatabaseRefuseTheSameCharactersInAName()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var ada = await EnrolAsync(site, "Alpha Racing", "Ada Owner", "ada@example.com");

        var server = Enumerable
            .Range(1, 0x10FFFF)
            .Where(point => point is < 0xD800 or > 0xDFFF && PasskeyNames.Kept("a" + char.ConvertFromUtf32(point) + "b") is null)
            .ToArray();
        var check = await Look<string>(
            "select pg_get_expr(conbin, conrelid) from pg_constraint where conname = 'credential_label_shape' and conrelid = 'account.credential'::regclass"
        );
        var database = await Look<int[]>(
            $"""
            select array_agg(point order by point)
            from generate_series(1, 1114111) as point, lateral (select 'a' || chr(point) || 'b' as label) as named
            where (point < 55296 or point > 57343) and not ({check})
            """
        );
        Assert.Equal(server, database);
        Assert.Subset(server.ToHashSet(), new HashSet<int>([0x0A, 0x85, .. Unseen]));

        await using var hand = cluster.AsSuperuser();
        foreach (var point in Unseen)
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() =>
                hand.RunAsync(
                    "update account.credential set label = @label where user_id = @user",
                    Cancel,
                    ("label", "Desk" + char.ConvertFromUtf32(point) + "key"),
                    ("user", ada.Account)
                )
            );
            Assert.Equal((PostgresErrorCodes.CheckViolation, "credential_label_shape"), (refused.SqlState, refused.ConstraintName));
        }

        Assert.Equal(1L, await Look<long>("select count(*) from account.credential where user_id = @user and label is null", ("user", ada.Account)));
    }

    /// <summary>
    /// A passkey removed with a fresh pass of another of the account's passkeys. What went is
    /// exactly the passkey and every pass of the account; what changed is every sign-in of the
    /// account revoked and every code of it not yet redeemed used; what came is the account's
    /// event, which names the passkey by its id. The other account's every row is as it was. The
    /// passkey removed signs in no more, a session made before is refused by the guard at the web
    /// server's next request, and the passkey that remains signs in.
    /// </summary>
    [Fact]
    public async Task ARemovalEndsEverySignInOfTheAccountAndThePasskeySignsInNoMore()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var ada = await EnrolAsync(site, "Alpha Racing", "Ada Owner", "ada@example.com");
        var eve = await EnrolAsync(site, "Bravo Racing", "Eve Other", "eve@example.com");
        var (phone, finished) = await AddAsync(site, ada, ada.Key, "Phone");
        var (first, second) = (Listed(finished.Json)[0].Id, Listed(finished.Json)[1].Id);
        var session = await World.SignInAsync(cluster, ada.Team, ada.Account, Cancel);
        var evesSession = await World.SignInAsync(cluster, eve.Team, eve.Account, Cancel);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                "insert into account.auth_code (user_id, team_id, client, code_hash, pkce_challenge, expires_at) values (@user, @team, 'web', @hash, @hash, now() + interval '1 minute')",
                Cancel,
                ("user", ada.Account),
                ("team", ada.Team),
                ("hash", World.MadeUp())
            );
        }

        var pass = await PassAsync(site, phone);
        var before = await EveryRowAsync();
        var mark = site.Log.Lines.Count;

        var removed = await site.PostAsync(SignInApi.RemovePasskeyPath, RemoveBody(pass, first));

        Assert.Equal((HttpStatusCode.OK, true), (removed.Status, removed.NoStore));
        Assert.Equal((true, false), (removed.Json.GetProperty("removed").GetBoolean(), removed.Json.GetProperty("last").GetBoolean()));
        Assert.Equal([(second, "Phone")], Listed(removed.Json));
        Assert.Equal("passkey removed", removed.Json.GetProperty("events")[0].GetProperty("kind").GetString());
        var after = await EveryRowAsync();
        var (gone, came) = (DeleteAccountApiTests.Missing(before, after), DeleteAccountApiTests.Missing(after, before));
        Assert.All(gone, each => Assert.Equal(ada.Account.ToString(), Text(each.Row, "user_id")));
        Assert.Equal(first.ToString(), Text(Assert.Single(gone, each => each.Table == "account.credential").Row, "id"));
        Assert.Equal(
            before["account.page_pass"].Select(row => JsonNode.Parse(row)!.AsObject()).Count(row => Text(row, "user_id") == ada.Account.ToString()),
            gone.Count(each => each.Table == "account.page_pass")
        );
        Assert.DoesNotContain(after["account.page_pass"].Select(row => JsonNode.Parse(row)!.AsObject()), row => Text(row, "user_id") == ada.Account.ToString());
        var revoked = came.Where(each => each.Table == "account.sign_in").Select(each => each.Row).ToList();
        Assert.Equal(gone.Count(each => each.Table == "account.sign_in"), revoked.Count);
        Assert.All(revoked, row => Assert.NotEqual("", Text(row, "revoked_at")));
        Assert.All(came.Where(each => each.Table == "account.auth_code"), each => Assert.NotEqual("", Text(each.Row, "used_at")));
        Assert.Equal(
            ["account.auth_code", "account.credential", "account.page_pass", "account.sign_in"],
            gone.Select(each => each.Table).Distinct().Order(StringComparer.Ordinal)
        );
        Assert.Equal(
            ["account.auth_code", "account.sign_in", "account.user_security_event"],
            came.Select(each => each.Table).Distinct().Order(StringComparer.Ordinal)
        );
        var recorded = Assert.Single(came, each => each.Table == "account.user_security_event").Row;
        Assert.Equal("passkey removed", Text(recorded, "kind"));
        Assert.Matches($"^passkey {first}: [0-9]+ passes removed, 1 codes and 1 sign-ins ended$", Text(recorded, "detail"));
        Assert.Matches(
            $"^Information: Passkey {first} of account {ada.Account} was removed: [0-9]+ passes removed, 1 codes and 1 sign-ins ended\\.$",
            Assert.Single(site.Log.Since(mark))
        );
        Assert.DoesNotContain(site.Log.Lines, line => line.Contains("Phone", StringComparison.Ordinal));

        // Eve's every row is as it was.
        bool Eves(string row) => row.Contains(eve.Account.ToString(), StringComparison.Ordinal);
        Assert.Equal(
            before.SelectMany(table => table.Value.Where(Eves).Select(row => $"{table.Key} {row}")).Order(StringComparer.Ordinal),
            after.SelectMany(table => table.Value.Where(Eves).Select(row => $"{table.Key} {row}")).Order(StringComparer.Ordinal)
        );

        var refused = await Assert.ThrowsAsync<PostgresException>(() =>
            World.AsServerAsync(cluster, session, connection => connection.ScalarAsync<Guid>("select guard.team_id()", Cancel), Cancel)
        );
        Assert.Equal("guard: refused", refused.MessageText);
        Assert.Equal(eve.Team, await World.AsServerAsync(cluster, evesSession, connection => connection.ScalarAsync<Guid>("select guard.team_id()", Cancel), Cancel));
        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), ((await SignInAsync(site, ada.Key)).Status, (await SignInAsync(site, ada.Key)).Body));
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(site, phone)).Status);
        // The page's pass went with the rest.
        Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsync(SignInApi.RenamePasskeyPath, RenameBody(pass, second, "Mine"))).Status);
    }

    /// <summary>The account's last passkey is not removed: the answer says so, and every row is as it was.</summary>
    [Fact]
    public async Task TheLastPasskeyIsNotRemoved()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var ada = await EnrolAsync(site, "Alpha Racing", "Ada Owner", "ada@example.com");
        var pass = await PassAsync(site, ada.Key);
        var only = await Look<Guid>("select id from account.credential where user_id = @user", ("user", ada.Account));
        var before = await EveryRowAsync();
        var mark = site.Log.Lines.Count;

        var kept = await site.PostAsync(SignInApi.RemovePasskeyPath, RemoveBody(pass, only));

        Assert.Equal(HttpStatusCode.OK, kept.Status);
        Assert.Equal((false, true), (kept.Json.GetProperty("removed").GetBoolean(), kept.Json.GetProperty("last").GetBoolean()));
        Assert.Equal([(only, null)], Listed(kept.Json));
        Unchanged(before, await EveryRowAsync(), "the last passkey");
        Assert.Equal([$"Information: Passkey {only} of account {ada.Account} was not removed: it is the account's last."], site.Log.Since(mark));
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(site, ada.Key)).Status);
    }

    /// <summary>
    /// What the routes refuse, each with the one answer that says nothing of why, and each writing
    /// nothing: to begin, a pass that is not fresh, has expired or is a team's, an address that is
    /// another account's, a name that cannot be one; to finish, a ceremony of another kind (a
    /// sign-in's, a recovery's), another account's ceremony, the pass of another account, an
    /// expired pass, a name that cannot be one, a ceremony that does not exist; the ceremony of this
    /// kind at every other route that takes a ceremony (a sign-in, a recovery, an invitation's
    /// acceptance); to remove, a pass that is not fresh or is a team's, another account's
    /// passkey, a passkey that does not exist. Then the ceremony, unspent by all of it, adds the
    /// passkey.
    /// </summary>
    [Fact]
    public async Task WhatIsRefusedWritesNothing()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var ada = await EnrolAsync(site, "Alpha Racing", "Ada Owner", "ada@example.com");
        var eve = await EnrolAsync(site, "Bravo Racing", "Eve Other", "eve@example.com");
        var (_, two) = await AddAsync(site, ada, ada.Key, "Phone");
        var second = Listed(two.Json)[1].Id;
        var evesPasskey = await Look<Guid>("select id from account.credential where user_id = @user", ("user", eve.Account));
        var charlie = await UnacceptedTeamAsync("Charlie Racing", "Chris New", "chris@example.com");

        var fresh = await PassAsync(site, ada.Key);
        var stale = await PlantedPassAsync(ada.Account, "3 minutes");
        var expired = await PlantedPassAsync(ada.Account, "6 minutes");
        var teams = (await site.TeamAsync(fresh, ada.Team)).Json.GetProperty("pass").GetString()!;
        var evesPass = await PassAsync(site, eve.Key);
        var adas = await site.PostAsync(SignInApi.BeginPasskeyPath, BeginBody(fresh, ada.Address));
        var eves = await site.PostAsync(SignInApi.BeginPasskeyPath, BeginBody(evesPass, eve.Address));
        var signIn = await site.BeginAsync();
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(SignInApi.AskRecoveryPath, new JsonObject { ["address"] = ada.Address }.ToJsonString())).Status);
        var token = RecoveryLink().Match(Assert.Single(((RecordingMail)site.Mail).Sent).Text).Groups[1].Value;
        var recovery = await site.PostAsync(SignInApi.OpenRecoveryPath, new JsonObject { ["token"] = token }.ToJsonString());
        var opened = await site.OpenAsync(charlie);
        var key = new SoftAuthenticator();
        var answer = key.Register(adas.Options, SignInSite.Origin);
        var assertion = ada.Key.Assert(signIn.Options, SignInSite.Origin, ++count);

        var refusals = new (string What, string Path, string Body)[]
        {
            ("begin, a pass not fresh", SignInApi.BeginPasskeyPath, BeginBody(stale, ada.Address)),
            ("begin, a pass expired", SignInApi.BeginPasskeyPath, BeginBody(expired, ada.Address)),
            ("begin, a team's pass", SignInApi.BeginPasskeyPath, BeginBody(teams, ada.Address)),
            ("begin, another account's address", SignInApi.BeginPasskeyPath, BeginBody(fresh, eve.Address)),
            ("begin, a name too long", SignInApi.BeginPasskeyPath, BeginBody(fresh, ada.Address, new string('x', 61))),
            ("begin, a name of two lines", SignInApi.BeginPasskeyPath, BeginBody(fresh, ada.Address, "Desk\nkey")),
            ("finish, a sign-in's ceremony", SignInApi.FinishPasskeyPath, FinishBody(fresh, signIn.Ceremony, answer)),
            ("finish, a recovery's ceremony", SignInApi.FinishPasskeyPath, FinishBody(fresh, recovery.Ceremony, answer)),
            ("finish, an invitation's ceremony", SignInApi.FinishPasskeyPath, FinishBody(fresh, opened.Ceremony, answer)),
            ("finish, another account's ceremony", SignInApi.FinishPasskeyPath, FinishBody(fresh, eves.Ceremony, answer)),
            ("finish, another account's pass", SignInApi.FinishPasskeyPath, FinishBody(evesPass, adas.Ceremony, answer)),
            ("finish, a pass expired", SignInApi.FinishPasskeyPath, FinishBody(expired, adas.Ceremony, answer)),
            ("finish, a team's pass", SignInApi.FinishPasskeyPath, FinishBody(teams, adas.Ceremony, answer)),
            ("finish, a name too long", SignInApi.FinishPasskeyPath, FinishBody(fresh, adas.Ceremony, answer, new string('x', 61))),
            ("finish, no such ceremony", SignInApi.FinishPasskeyPath, FinishBody(fresh, Guid.CreateVersion7(), answer)),
            ("a sign-in, with this ceremony", SignInApi.FinishPath, new JsonObject { ["ceremony"] = adas.Ceremony.ToString("D"), ["credential"] = JsonNode.Parse(assertion) }.ToJsonString()),
            (
                "a recovery, with this ceremony",
                SignInApi.FinishRecoveryPath,
                new JsonObject { ["token"] = token, ["ceremony"] = adas.Ceremony.ToString("D"), ["credential"] = JsonNode.Parse(answer) }.ToJsonString()
            ),
            ("an invitation's acceptance, with this ceremony", SignInApi.AcceptPath, SignInSite.AcceptBody(charlie, adas.Ceremony, answer, World.Adult)),
            ("remove, a pass not fresh", SignInApi.RemovePasskeyPath, RemoveBody(stale, second)),
            ("remove, a team's pass", SignInApi.RemovePasskeyPath, RemoveBody(teams, second)),
            ("remove, another account's passkey", SignInApi.RemovePasskeyPath, RemoveBody(fresh, evesPasskey)),
            ("remove, no such passkey", SignInApi.RemovePasskeyPath, RemoveBody(fresh, Guid.CreateVersion7())),
        };

        foreach (var (what, path, body) in refusals)
        {
            var before = await EveryRowAsync();
            var refused = await site.PostAsync(path, body);
            Assert.True((refused.Status, refused.Body) == (HttpStatusCode.BadRequest, Answer.RefusedBody), $"{what}: {refused.Status} {refused.Body}");
            Unchanged(before, await EveryRowAsync(), what);
        }

        // The ceremony, unspent, adds the passkey; the others are still open for their own routes.
        var finished = await site.PostAsync(SignInApi.FinishPasskeyPath, FinishBody(fresh, adas.Ceremony, answer));
        Assert.Equal(HttpStatusCode.OK, finished.Status);
        Assert.Equal(3, Listed(finished.Json).Count);
        Assert.Equal(HttpStatusCode.OK, (await site.FinishAsync(signIn.Ceremony, assertion)).Status);
    }

    [GeneratedRegex(@"/recovery#([A-Za-z0-9_-]{43})\n")]
    private static partial Regex RecoveryLink();

    /// <summary>
    /// An answer the passkey library refuses (signed for another challenge) spends the ceremony and
    /// writes nothing else; the ceremony then adds nothing.
    /// </summary>
    [Fact]
    public async Task AnAnswerTheLibraryRefusesSpendsTheCeremonyAlone()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var ada = await EnrolAsync(site, "Alpha Racing", "Ada Owner", "ada@example.com");
        var pass = await PassAsync(site, ada.Key);
        var begun = await site.PostAsync(SignInApi.BeginPasskeyPath, BeginBody(pass, ada.Address));
        var key = new SoftAuthenticator();
        var before = await EveryRowAsync();

        var refused = await site.PostAsync(
            SignInApi.FinishPasskeyPath,
            FinishBody(pass, begun.Ceremony, key.Register(begun.Options, SignInSite.Origin, challenge: Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32))))
        );

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (refused.Status, refused.Body));
        var after = await EveryRowAsync();
        var spent = Assert.Single(DeleteAccountApiTests.Missing(after, before));
        Assert.Equal("account.webauthn_ceremony", spent.Table);
        Assert.NotEqual("", Text(spent.Row, "used_at"));
        Assert.Single(DeleteAccountApiTests.Missing(before, after));
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await site.PostAsync(SignInApi.FinishPasskeyPath, FinishBody(pass, begun.Ceremony, key.Register(begun.Options, SignInSite.Origin)))).Status
        );
    }

    /// <summary>
    /// Ten at most: at nine, two ceremonies begin; the first finished takes place 10, the second
    /// is refused at finish and writes nothing; a third does not begin. A passkey removed frees its
    /// place, and the next is saved in the lowest free place.
    /// </summary>
    [Fact]
    public async Task TenAtMostAndTheLowestFreePlace()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var ada = await EnrolAsync(site, "Alpha Racing", "Ada Owner", "ada@example.com");
        await PlantPasskeysAsync(ada.Account, 2, 3, 4, 5, 6, 7, 8, 9);
        var pass = await PassAsync(site, ada.Key);
        var first = await site.PostAsync(SignInApi.BeginPasskeyPath, BeginBody(pass, ada.Address));
        var second = await site.PostAsync(SignInApi.BeginPasskeyPath, BeginBody(pass, ada.Address));
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first.Status, second.Status));

        var tenth = await site.PostAsync(SignInApi.FinishPasskeyPath, FinishBody(pass, first.Ceremony, new SoftAuthenticator().Register(first.Options, SignInSite.Origin)));
        Assert.Equal(HttpStatusCode.OK, tenth.Status);
        Assert.Equal(10, Listed(tenth.Json).Count);
        Assert.Equal(10, await Look<short>("select max(place) from account.credential where user_id = @user", ("user", ada.Account)));

        var before = await EveryRowAsync();
        var eleventh = await site.PostAsync(SignInApi.FinishPasskeyPath, FinishBody(pass, second.Ceremony, new SoftAuthenticator().Register(second.Options, SignInSite.Origin)));
        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (eleventh.Status, eleventh.Body));
        Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsync(SignInApi.BeginPasskeyPath, BeginBody(pass, ada.Address))).Status);
        Unchanged(before, await EveryRowAsync(), "an eleventh");

        var fourth = await Look<Guid>("select id from account.credential where user_id = @user and place = 4", ("user", ada.Account));
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(SignInApi.RemovePasskeyPath, RemoveBody(pass, fourth))).Status);
        var (key, added) = await AddAsync(site, ada, ada.Key, "Fourth again");
        Assert.Equal(HttpStatusCode.OK, added.Status);
        Assert.Equal(
            4,
            await Look<short>("select place from account.credential where credential_id = @id", ("id", key.CredentialId))
        );
    }

    /// <summary>
    /// A passkey answered with the user handle of another account than the pass's (which the
    /// library does not give for a ceremony of this account, so a stand-in for it does) is
    /// refused: the ceremony is spent, and no passkey is saved.
    /// </summary>
    [Fact]
    public async Task APasskeyOfAnotherAccountIsNotSaved()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var credential = await Look<byte[]>("select credential_id from account.credential where user_id = @user", ("user", alpha.User));
        var pass = await World.AccountPassAsync(cluster, alpha.User, credential, Cancel);
        var address = await Look<string>("select email from account.user_account where id = @user", ("user", alpha.User));
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var signIn = new SignInDatabase(database);
        var opened = Assert.IsType<SignInStep<NewPasskeyOpening>.Done>(
            await signIn.BeginNewPasskeyAsync(
                pass,
                address,
                DateTimeOffset.UtcNow.AddMinutes(5),
                (registrant, _) => Task.FromResult(new RegistrationCeremony("{}", registrant.Account.ToString("D"))),
                Cancel
            )
        );

        var added = await signIn.AddPasskeyAsync(
            pass,
            opened.Made.Ceremony,
            null,
            (_, _) => Task.FromResult<VerifiedPasskey?>(World.NewPasskey(bravo.User, RandomNumberGenerator.GetBytes(16))),
            Cancel
        );

        Assert.Equal("the passkey's user handle is another account's than the pass's", Assert.IsType<SignInStep<PasskeyAdded>.Refused>(added).Why);
        Assert.Equal(1L, await Look<long>("select count(*) from account.credential where user_id = @user", ("user", alpha.User)));
        Assert.Equal(1L, await Look<long>("select count(*) from account.credential where user_id = @user", ("user", bravo.User)));
        Assert.True(await Look<bool>("select used_at is not null from account.webauthn_ceremony where id = @id", ("id", opened.Made.Ceremony)));
    }
}
