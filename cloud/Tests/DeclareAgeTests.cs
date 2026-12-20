using System.Security.Cryptography;
using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// Who may join by an invitation (#434 B7; #433, rulings 16, 94, 95 and 96; slice 6), by the data
/// layer's own acceptance, the passkey library stood in for, both ways of accepting: a new account
/// declares its birth date and its country, and an account that exists is not asked, its stored
/// birth date read as a bool for each age. Each age on the day before and on the day, by the
/// day the step is given, the 29th of February too; every country refused, and some taken; a
/// refusal compared over every table; a scoped invitation and a guardian's consent arriving on
/// the membership.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class DeclareAgeTests(TestCluster cluster)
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

    /// <summary>An invitation planted in the team, pending, to the address, naming a new person, made by <paramref name="by"/>: its key.</summary>
    private async Task<InvitationKey> InviteAsync(Guid team, string address, Guid by, string role = "driver", bool scoped = false, bool consent = false)
    {
        var token = World.MadeUp();
        await HandAsync(
            """
            with person as (insert into team.person (team_id, id, name) values (@team, uuidv7(), 'Made-up Person') returning id)
            insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at, scoped, guardian_consent_at)
            select @team, uuidv7(), @email, @role, person.id, @by, @token, now() + interval '7 days', @scoped,
                case when @consent then now() - interval '1 day' end
            from person
            """,
            ("team", team),
            ("email", address),
            ("role", role),
            ("by", by),
            ("token", token),
            ("scoped", scoped),
            ("consent", consent)
        );
        return new InvitationKey(team, token);
    }

    /// <summary>A team made by make-team for the address, its owner's invitation pending: its key.</summary>
    private async Task<InvitationKey> OwnersInvitationAsync(string name, string address)
    {
        var token = World.MadeUp();
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var made = Assert.IsType<TeamMaking.Made>(
            await new SignInDatabase(database).MakeTeamAsync(new NewTeam(name, "Made-up Owner", address, token, DateTimeOffset.UtcNow.AddDays(7)), World.Unmailed, Cancel)
        );
        return new InvitationKey(made.Team, token);
    }

    /// <summary>The invitation's link opened by the data layer's own method: its ceremony, of the kind the address asks.</summary>
    private async Task<Guid> OpenAsync(InvitationKey key, bool hasAccount)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var opened = Assert.IsType<InvitationOpening.Opened>(
            await new SignInDatabase(database).OpenInvitationAsync(
                key,
                DateTimeOffset.UtcNow.AddMinutes(5),
                (registrant, _) => Task.FromResult(new RegistrationCeremony("{}", registrant.Account.ToString("D"))),
                _ => Task.FromResult(new SignInCeremony("{}", "{}")),
                Cancel
            )
        );
        Assert.Equal(hasAccount, opened.HasAccount);
        return opened.Ceremony;
    }

    /// <summary>A new account's acceptance, with what it declares, on the day given.</summary>
    private async Task<InvitationAcceptance> AcceptNewAsync(InvitationKey key, Guid ceremony, Declared? declared, DateOnly today)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).AcceptInvitationAsync(
            key,
            ceremony,
            declared,
            today,
            (state, _) => Task.FromResult<VerifiedPasskey?>(World.NewPasskey(Guid.Parse(state), RandomNumberGenerator.GetBytes(16))),
            World.NoAssertion,
            new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
            Cancel
        );
    }

    /// <summary>An account's acceptance with its own passkey, on the day given: its counter one above the one stored.</summary>
    private async Task<InvitationAcceptance> AcceptExistingAsync(InvitationKey key, Guid ceremony, TeamOf account, DateOnly today)
    {
        var count = await Look<long>("select sign_count from account.credential where user_id = @user", ("user", account.User));
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).AcceptInvitationAsync(
            key,
            ceremony,
            null,
            today,
            (_, _) => throw new InvalidOperationException("The ceremony is an assertion."),
            (_, _) => Task.FromResult<AssertedPasskey?>(new AssertedPasskey(account.User, account.Credential, (uint)count + 1)),
            new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
            Cancel
        );
    }

    /// <summary>
    /// Every row of every table of the team's, the accounts' and the operator's schemas, each as
    /// JSON without a ceremony's use (<c>used_at</c>), which a refusal writes: what it must leave
    /// as it was.
    /// </summary>
    private async Task<string> EveryRowAsync()
    {
        await using var source = cluster.AsSuperuser();
        await using var look = await source.OpenConnectionAsync(Cancel);
        var tables = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        var rows = new List<string>();
        foreach (var table in tables)
        {
            rows.Add(
                table
                    + ":\n"
                    + await look.ScalarAsync<string>(
                        $"select coalesce(string_agg(row, E'\n' order by row), '') from (select (to_jsonb(t) - 'used_at')::text as row from {table} t) rows",
                        Cancel
                    )
            );
        }

        return string.Join("\n", rows);
    }

    /// <summary>The age rules, each refused the day before the person is of age and taken on the day.</summary>
    /// <param name="Rule">What the log is told the day before.</param>
    public sealed record AgeCase(string Rule, string Role, bool Consent, DateOnly Born, DateOnly DayBefore, DateOnly OnTheDay);

    private static readonly Dictionary<string, AgeCase> AgeCases = new()
    {
        ["13"] = new("under 13", "driver", true, new(2013, 7, 1), new(2026, 6, 30), new(2026, 7, 1)),
        ["13, born on the 29th of February: the 1st of March of a year with none"] = new("under 13", "driver", true, new(2012, 2, 29), new(2025, 2, 28), new(2025, 3, 1)),
        ["16 without a guardian's consent"] = new("under 16, by an invitation that carries no guardian's consent", "driver", false, new(2010, 7, 1), new(2026, 6, 30), new(2026, 7, 1)),
        ["16, born on the 29th of February: the 29th of a year with one"] = new("under 16, by an invitation that carries no guardian's consent", "viewer", false, new(2008, 2, 29), new(2024, 2, 28), new(2024, 2, 29)),
        ["18 to own the team"] = new("under 18, by an owner's invitation", "owner", false, new(2008, 7, 1), new(2026, 6, 30), new(2026, 7, 1)),
        ["18, born on the 29th of February: the 1st of March of a year with none"] = new("under 18, by an owner's invitation", "owner", false, new(2008, 2, 29), new(2026, 2, 28), new(2026, 3, 1)),
    };

    public static readonly TheoryData<string, bool> AgeRules = new(
        AgeCases.Keys.SelectMany(rule => new[] { (rule, false), (rule, true) })
    );

    /// <summary>
    /// Each age, both ways of accepting: refused the day before, nothing but the ceremony's use
    /// written (every table compared), and the rule given for the log; taken on the day, by a fresh
    /// ceremony of the same invitation. A new account keeps what it declared; an account that
    /// exists is read, never written.
    /// </summary>
    [Theory]
    [MemberData(nameof(AgeRules))]
    public async Task EachAgeIsRefusedTheDayBeforeAndTakenOnTheDay(string rule, bool hasAccount)
    {
        var age = AgeCases[rule];
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var address = hasAccount ? World.OwnerAddress("alpha") : "made-up.person@example.com";
        if (hasAccount)
        {
            await HandAsync("update account.user_account set birth_date = @born where id = @user", ("born", age.Born), ("user", alpha.User));
        }

        var key = age.Role == "owner" ? await OwnersInvitationAsync("charlie", address) : await InviteAsync(bravo.Team, address, bravo.Person, age.Role, consent: age.Consent);
        var declared = new Declared(age.Born, "JP");
        Task<InvitationAcceptance> AcceptAsync(Guid ceremony, DateOnly today) =>
            hasAccount ? AcceptExistingAsync(key, ceremony, alpha, today) : AcceptNewAsync(key, ceremony, declared, today);

        var ceremony = await OpenAsync(key, hasAccount);
        var before = await EveryRowAsync();
        var refused = Assert.IsType<InvitationAcceptance.NotAllowed>(await AcceptAsync(ceremony, age.DayBefore));

        Assert.StartsWith(age.Rule, refused.Rule, StringComparison.Ordinal);
        Assert.DoesNotContain(age.Born.Year.ToString("D4", System.Globalization.CultureInfo.InvariantCulture), refused.Rule, StringComparison.Ordinal);
        Assert.Equal(before, await EveryRowAsync());
        Assert.NotNull(await Look<DateTime?>("select used_at from account.webauthn_ceremony where id = @id", ("id", ceremony)));

        var accepted = Assert.IsType<InvitationAcceptance.Accepted>(await AcceptAsync(await OpenAsync(key, hasAccount), age.OnTheDay));
        Assert.Equal(
            $"{age.Born:yyyy-MM-dd} JP {age.Role}",
            await Look<string>(
                """
                select format('%s %s %s', a.birth_date, a.country, m.role)
                from account.user_account a join team.membership m on m.user_id = a.id and m.team_id = @team
                where a.id = @user
                """,
                ("user", accepted.Account),
                ("team", accepted.Team)
            )
        );
    }

    /// <summary>
    /// An account that exists with no birth date stored is under every age (#433, ruling 94): it
    /// is refused, whatever the invitation, and nothing but the ceremony's use is written. One
    /// with no country passes: none is asked of it.
    /// </summary>
    [Theory]
    [InlineData("driver", true)]
    [InlineData("owner", false)]
    public async Task AnAccountWithNoBirthDateIsRefusedAndOneWithNoCountryIsNot(string role, bool consent)
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await HandAsync("update account.user_account set birth_date = null where id = @user", ("user", alpha.User));
        var key = role == "owner"
            ? await OwnersInvitationAsync("charlie", World.OwnerAddress("alpha"))
            : await InviteAsync(bravo.Team, World.OwnerAddress("alpha"), bravo.Person, role, consent: consent);
        var ceremony = await OpenAsync(key, true);
        var before = await EveryRowAsync();

        var refused = Assert.IsType<InvitationAcceptance.NotAllowed>(await AcceptExistingAsync(key, ceremony, alpha, World.Today));

        Assert.Equal("under 13 (by the account's stored birth date, or none stored)", refused.Rule);
        Assert.Equal(before, await EveryRowAsync());

        await HandAsync("update account.user_account set birth_date = date '1985-07-21', country = null where id = @user", ("user", alpha.User));
        Assert.IsType<InvitationAcceptance.Accepted>(await AcceptExistingAsync(key, await OpenAsync(key, true), alpha, World.Today));
    }

    /// <summary>
    /// Every country where the service is not offered is refused, as is a code ISO 3166-1 does not
    /// assign (reserved, user-assigned or written otherwise), each with its reason for the log and
    /// never the code; nothing but the ceremony's use written. Others are taken and kept: among
    /// them other countries' territories, the states of their own among the EEA's (Andorra,
    /// Monaco, San Marino, the Vatican) and Antarctica.
    /// </summary>
    [Fact]
    public async Task EveryCountryNotOfferedIsRefusedAndOthersAreTaken()
    {
        await World.DeployAsync(cluster, Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var refusals = Countries.NotOffered.Keys.Select(code => (code, "a country where the service is not offered"))
            .Concat(new[] { "UK", "EU", "EL", "XK", "ZZ", "AA", "QM" }.Select(code => (code, "not a country")));
        var n = 0;
        foreach (var (code, why) in refusals)
        {
            var key = await InviteAsync(bravo.Team, $"made-up.{++n}@example.com", bravo.Person);
            var ceremony = await OpenAsync(key, false);
            var before = await EveryRowAsync();

            var refused = await AcceptNewAsync(key, ceremony, new Declared(World.Adult.BirthDate, code), World.Today);

            Assert.Equal(new InvitationAcceptance.NotAllowed(why), refused);
            Assert.Equal(before, await EveryRowAsync());
        }

        foreach (var code in new[] { "JP", "US", "CA", "AU", "NZ", "KR", "BR", "TR", "UA", "GU", "HK", "AD", "MC", "SM", "VA", "AQ" })
        {
            var key = await InviteAsync(bravo.Team, $"made-up.{++n}@example.com", bravo.Person);
            var accepted = Assert.IsType<InvitationAcceptance.Accepted>(
                await AcceptNewAsync(key, await OpenAsync(key, false), new Declared(World.Adult.BirthDate, code), World.Today)
            );
            Assert.Equal(code, await Look<string>("select country from account.user_account where id = @id", ("id", accepted.Account)));
        }
    }

    /// <summary>
    /// A registration with nothing declared, or a birth date before 1900, is refused as any
    /// answer that is not one, before the passkey library is asked; nothing but the ceremony's
    /// use is written.
    /// </summary>
    [Fact]
    public async Task ARegistrationThatDeclaresNothingOrADateBefore1900IsRefused()
    {
        await World.DeployAsync(cluster, Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        foreach (var declared in new Declared?[] { null, new(new DateOnly(1899, 12, 31), "JP") })
        {
            var key = await InviteAsync(bravo.Team, "made-up.person@example.com", bravo.Person);
            var ceremony = await OpenAsync(key, false);
            var before = await EveryRowAsync();
            await using var database = cluster.Service(TestCluster.Logins.SignIn);

            var refused = await new SignInDatabase(database).AcceptInvitationAsync(
                key,
                ceremony,
                declared,
                World.Today,
                (_, _) => throw new InvalidOperationException("The passkey library was asked."),
                World.NoAssertion,
                new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
                Cancel
            );

            Assert.Same(InvitationAcceptance.Refused.Instance, refused);
            Assert.Equal(before, await EveryRowAsync());
            await HandAsync("update team.invitation set revoked_at = now() where team_id = @team and accepted_at is null", ("team", bravo.Team));
        }
    }

    /// <summary>
    /// A scoped invitation and a guardian's consent arrive on the membership a new account makes
    /// (#433, rulings 95 and 96), as on one an account that exists makes: scoped where it was, the
    /// consent with when it was confirmed and whoever invited as who confirmed it; an invitation
    /// with neither makes a member with neither. Someone of 13 joins by the consent.
    /// </summary>
    [Theory]
    [InlineData(false, false, "not scoped; no consent")]
    [InlineData(true, false, "scoped; no consent")]
    [InlineData(false, true, "not scoped; consent by the inviter")]
    [InlineData(true, true, "scoped; consent by the inviter")]
    public async Task ScopedAndConsentArriveOnANewAccountsMembership(bool scoped, bool consent, string arrived)
    {
        await World.DeployAsync(cluster, Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var (inviter, _) = await World.AddMemberAsync(cluster, bravo, "Made-up Engineer", "engineer", Cancel);
        var by = await Look<Guid>("select person_id from team.membership where id = @id", ("id", inviter));
        var key = await InviteAsync(bravo.Team, "made-up.person@example.com", by, "driver", scoped, consent);
        var born = consent ? World.Today.AddYears(-13) : World.Today.AddYears(-16);

        var accepted = Assert.IsType<InvitationAcceptance.Accepted>(await AcceptNewAsync(key, await OpenAsync(key, false), new Declared(born, "NZ"), World.Today));

        Assert.Equal(
            arrived,
            await Look<string>(
                """
                select format('%s; %s',
                    case when m.scoped then 'scoped' else 'not scoped' end,
                    case when m.guardian_consent_at is null and m.guardian_consent_by is null then 'no consent'
                        when m.guardian_consent_at = i.guardian_consent_at and m.guardian_consent_by = @by then 'consent by the inviter'
                        else 'another consent' end)
                from team.membership m join team.invitation i on i.team_id = m.team_id and i.person_id = m.person_id
                where m.id = @membership
                """,
                ("membership", accepted.Membership),
                ("by", by)
            )
        );
    }
}
