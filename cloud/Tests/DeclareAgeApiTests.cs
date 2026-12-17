using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using InfernoCloud.Data;
using InfernoCloud.Service;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

/// <summary>
/// A new account's birth date and country through the sign-in service's routes (#434 B7; #433,
/// rulings 16, 94 and 95): each rule refused with the one answer of every refusal, its reason in
/// the log without the date or the country; and no log line and no answer, of an acceptance
/// taken, refused, malformed or failed in the database, that holds a declared date in any form a
/// date is written in, or a refused country.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class DeclareAgeApiTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    private async Task Hand(string sql, params (string, object)[] parameters)
    {
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(sql, Cancel, parameters);
    }

    /// <summary>An owner's invitation, by make-team, to a made-up address: its link.</summary>
    private async Task<InvitationLink> OwnersLinkAsync(string name)
    {
        var token = InvitationLink.NewToken();
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var made = Assert.IsType<TeamMaking.Made>(
            await new SignInDatabase(database).MakeTeamAsync(
                new NewTeam(name, "Made-up Owner", $"owner@{name}.example.com", InvitationLink.HashOf(token), DateTimeOffset.UtcNow.AddDays(7)),
                World.Unmailed,
                Cancel
            )
        );
        return new InvitationLink(made.Team, token);
    }

    /// <summary>A driver's invitation of a team made for it, carrying a guardian's consent or not, to a made-up address: its link.</summary>
    private async Task<InvitationLink> DriversLinkAsync(bool consent)
    {
        var team = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var token = InvitationLink.NewToken();
        await Hand(
            """
            with person as (insert into team.person (team_id, id, name) values (@team, uuidv7(), 'Made-up Driver') returning id)
            insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at, guardian_consent_at)
            select @team, uuidv7(), 'driver@bravo.example.com', 'driver', person.id, @by, @hash, now() + interval '7 days',
                case when @consent then now() end
            from person
            """,
            ("team", team.Team),
            ("by", team.Person),
            ("hash", InvitationLink.HashOf(token)),
            ("consent", consent)
        );
        return new InvitationLink(team.Team, token);
    }

    /// <summary>
    /// Every way the date might be written into a log line or an answer: as the request had it,
    /// by .NET's own formats, invariant and of this machine's culture, and by hand in the usual
    /// orders.
    /// </summary>
    private static string[] WrittenForms(DateOnly date)
    {
        var at = date.ToDateTime(TimeOnly.MinValue);
        var formats = new[] { "yyyy-MM-dd", "yyyyMMdd", "dd/MM/yyyy", "MM/dd/yyyy", "M/d/yyyy", "d/M/yyyy", "dd.MM.yyyy", "yyyy/MM/dd", "d MMMM yyyy", "MMMM d, yyyy", "MMM d", "d MMM" };
        return
        [
            .. formats.Select(format => date.ToString(format, CultureInfo.InvariantCulture)),
            date.ToString(CultureInfo.InvariantCulture),
            date.ToString(CultureInfo.CurrentCulture),
            date.ToString("D", CultureInfo.InvariantCulture),
            date.ToString("O", CultureInfo.InvariantCulture),
            at.ToString(CultureInfo.InvariantCulture),
            at.ToString(CultureInfo.CurrentCulture),
            at.ToString("s", CultureInfo.InvariantCulture),
        ];
    }

    /// <summary>That nothing the service logged or answered holds the date or the country.</summary>
    private static void HoldsNeither(SignInSite site, IEnumerable<Answer> answers, DateOnly date, string country)
    {
        var said = site.Log.Lines.Concat(answers.Select(answer => answer.Body)).ToList();
        Assert.NotEmpty(site.Log.Lines);
        foreach (var form in WrittenForms(date).Distinct())
        {
            Assert.DoesNotContain(said, line => line.Contains(form, StringComparison.OrdinalIgnoreCase));
        }

        // The code, as a word, in the log (an answer's random pass could hold the two letters); no
        // answer has a member for either.
        var code = new Regex($@"\b{country}\b");
        Assert.DoesNotContain(site.Log.Lines, line => code.IsMatch(line));
        Assert.DoesNotContain(answers, answer => answer.Body.Contains("\"country\"", StringComparison.Ordinal) || answer.Body.Contains("\"birthDate\"", StringComparison.Ordinal));
    }

    private static readonly Dictionary<string, (bool Owner, bool Consent, int Years, string Country, string Logged)> Rules = new()
    {
        ["13 tomorrow, with a guardian's consent"] = (false, true, 13, "JP", "under 13"),
        ["16 tomorrow, by an invitation that carries no guardian's consent"] = (false, false, 16, "JP", "under 16, by an invitation that carries no guardian's consent"),
        ["18 tomorrow, by an owner's invitation"] = (true, false, 18, "JP", "under 18, by an owner's invitation"),
        ["living in Liechtenstein"] = (false, false, 30, "LI", "a country where the service is not offered"),
        ["living in a country of a code only reserved"] = (false, false, 30, "UK", "not a country"),
    };

    public static readonly TheoryData<string> RuleNames = [.. Rules.Keys];

    /// <summary>
    /// Each rule, through the routes: the one answer of every refusal (the page has said which
    /// rule before the passkey was made), the ceremony used and nothing else written, the reason
    /// in the log; neither the date nor the country in any log line or answer.
    /// </summary>
    [Theory]
    [MemberData(nameof(RuleNames))]
    public async Task EachRuleIsRefusedWithTheOneAnswerAndItsReasonInTheLog(string rule)
    {
        var (owner, consent, years, country, logged) = Rules[rule];
        await World.DeployAsync(cluster, Cancel);
        var link = owner ? await OwnersLinkAsync("charlie") : await DriversLinkAsync(consent);
        await using var site = new SignInSite(cluster);
        var born = World.Today.AddYears(-years).AddDays(1);
        var accounts = await Look<long>("select count(*) from account.user_account");

        var opened = await site.OpenAsync(link);
        var answer = await site.AcceptAsync(link, opened.Ceremony, new SoftAuthenticator().Register(opened.Options, SignInSite.Origin), new Declared(born, country));

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
        Assert.Contains($"Warning: A sign-in step was refused at accept: {logged}.", site.Log.Lines);
        Assert.Equal(
            $"accounts {accounts}, ceremony used",
            await Look<string>(
                "select format('accounts %s, ceremony %s', (select count(*) from account.user_account), (select case when used_at is null then 'unused' else 'used' end from account.webauthn_ceremony where id = @id))",
                ("id", opened.Ceremony)
            )
        );
        Assert.Equal(0L, await Look<long>("select count(*) from account.user_account where birth_date = @born", ("born", born)));
        HoldsNeither(site, [opened, answer], born, country);
    }

    /// <summary>
    /// The day an age is counted on is the UTC date of the service's clock: someone who is 13 on
    /// the next UTC date is refused by a service whose clock is now, and taken by one whose clock
    /// is just past that UTC midnight (when it is still the day before in a zone west of UTC).
    /// </summary>
    [Fact]
    public async Task AnAgeIsCountedOnTheServiceClocksUtcDate()
    {
        var now = DateTimeOffset.UtcNow;
        var midnight = new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
        var born = DateOnly.FromDateTime(midnight.UtcDateTime).AddYears(-Ages.Account);
        await World.DeployAsync(cluster, Cancel);
        var link = await DriversLinkAsync(consent: true);

        await using (var before = new SignInSite(cluster, clock: new ManualClock(now)))
        {
            var opened = await before.OpenAsync(link);
            var answer = await before.AcceptAsync(link, opened.Ceremony, new SoftAuthenticator().Register(opened.Options, SignInSite.Origin), new Declared(born, "NZ"));
            Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
            Assert.Contains("Warning: A sign-in step was refused at accept: under 13.", before.Log.Lines);
        }

        await using var after = new SignInSite(cluster, clock: new ManualClock(midnight.AddMinutes(30)));
        var again = await after.OpenAsync(link);
        var accepted = await after.AcceptAsync(link, again.Ceremony, new SoftAuthenticator().Register(again.Options, SignInSite.Origin), new Declared(born, "NZ"));
        Assert.Equal(HttpStatusCode.OK, accepted.Status);
        Assert.Equal($"{born:yyyy-MM-dd}", await Look<string>("select birth_date::text from account.user_account where email = 'driver@bravo.example.com'"));
    }

    /// <summary>
    /// No log line and no answer holds a declared date: of an acceptance taken and the sign-in
    /// after it; of a declaration malformed (the date in another order, half of it, the country
    /// in lower case), refused before the database is asked; and of the database refusing the
    /// account's row (a check put on the table by hand, whose message would carry the row). Nor
    /// does any row of any table but the account's: no audit row, security event or outbox.
    /// </summary>
    [Fact]
    public async Task NoLogLineOrAnswerHoldsADeclaredDate()
    {
        var born = new DateOnly(1979, 11, 23);
        await World.DeployAsync(cluster, Cancel);
        var answers = new List<Answer>();
        await using var site = new SignInSite(cluster);

        // Taken: the date and the country kept with the account, and in nothing said.
        var taken = await OwnersLinkAsync("alpha");
        var opened = await site.OpenAsync(taken);
        var accepted = await site.AcceptAsync(taken, opened.Ceremony, new SoftAuthenticator().Register(opened.Options, SignInSite.Origin), new Declared(born, "NZ"));
        Assert.Equal(HttpStatusCode.OK, accepted.Status);
        answers.AddRange([opened, accepted, await site.TeamAsync(accepted.Json.GetProperty("pass").GetString()!, taken.Team)]);
        Assert.Equal("1979-11-23 NZ", await Look<string>("select format('%s %s', birth_date, country) from account.user_account where email = 'owner@alpha.example.com'"));

        // Malformed: the one answer, before the database is asked, and the ceremony kept.
        var link = await OwnersLinkAsync("bravo");
        var again = await site.OpenAsync(link);
        answers.Add(again);
        var credential = new SoftAuthenticator().Register(again.Options, SignInSite.Origin);
        foreach (
            var (birthDate, country) in new (string?, string?)[] { ("23/11/1979", "NZ"), ("1979-11-23", null), (null, "NZ"), ("1979-11-23", "nz"), ("1979-11-23", "NZL"), ("1979-11-23T00:00:00", "NZ") }
        )
        {
            var body = System.Text.Json.Nodes.JsonNode.Parse(SignInSite.AcceptBody(link, again.Ceremony, credential))!.AsObject();
            if (birthDate is not null)
            {
                body["birthDate"] = birthDate;
            }

            if (country is not null)
            {
                body["country"] = country;
            }

            var refused = await site.PostAsync(SignInApi.AcceptPath, body.ToJsonString());
            Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (refused.Status, refused.Body));
            answers.Add(refused);
        }

        Assert.True(await Look<bool>("select used_at is null from account.webauthn_ceremony where id = @id", ("id", again.Ceremony)));

        // The database refusing the row: unavailable, and its message is not the row's.
        await Hand("alter table account.user_account add constraint made_up_refusal check (email <> 'owner@bravo.example.com')");
        var failed = await site.AcceptAsync(link, again.Ceremony, credential, new Declared(born, "NZ"));
        await Hand("alter table account.user_account drop constraint made_up_refusal");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.Status);
        Assert.Contains(site.Log.Lines, line => line.StartsWith("Error: ", StringComparison.Ordinal));
        answers.Add(failed);

        HoldsNeither(site, answers, born, "NZ");
        Assert.Equal(["account.user_account"], await TablesHoldingAsync(born.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
    }

    /// <summary>The tables of ours (every schema but the database's own) with a row whose JSON holds <paramref name="text"/>.</summary>
    private async Task<string[]> TablesHoldingAsync(string text)
    {
        await using var look = cluster.AsSuperuser();
        var tables = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where c.relkind in ('r', 'p') and n.nspname not in ('pg_catalog', 'information_schema') and n.nspname not like 'pg\_%'
            """,
            Cancel
        );
        var holding = new List<string>();
        foreach (var table in tables)
        {
            if (await look.ScalarAsync<bool>($"select exists (select from {table} t where strpos(to_jsonb(t)::text, '{text}') > 0)", Cancel))
            {
                holding.Add(table);
            }
        }

        return [.. holding];
    }
}
