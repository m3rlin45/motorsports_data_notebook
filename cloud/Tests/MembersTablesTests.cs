using System.Security.Cryptography;
using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// What slice 6's columns rest on (#434 B1, B4, B7, B8; #443 K3.1, K3.3, K8; 0006): who may read
/// and write each new column, by name; the checks an invitation, a membership and an account are
/// held to, an admin never scoped among them (0007); who invited and who confirmed a guardian's
/// consent, plain ids; that a revoked invitation is not accepted; who a membership's audit entry
/// says acted, and its consent; and
/// every statement of the sign-in service as it is, planned under the sign-in service's own role.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class MembersTablesTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private async Task<TeamOf> OneTeam()
    {
        await World.DeployAsync(cluster, Cancel);
        return await World.MakeTeamAsync(cluster, "alpha", Cancel);
    }

    private Task SignIn(Func<NpgsqlConnection, Task> work) => World.AsSignInAsync(cluster, work, Cancel);

    /// <summary>
    /// Every statement of the sign-in service and of its commands (SignInSql and the file of those
    /// that cross teams), each planned on the sign-in service's login under its role, with every
    /// argument null: planning a statement checks every right it needs, as running it would. Each
    /// one the database refuses, by its name and the refusal.
    /// </summary>
    internal static async Task<List<string>> RefusedToTheSignInServiceAsync(TestCluster cluster, CancellationToken cancel)
    {
        var (statements, made) = StatementScan.OfTheBuild();
        Assert.Empty(made);
        string[] files = [nameof(SignInSql) + ".cs", StatementScan.AcrossTeamsFile];
        var ours = statements.Where(statement => files.Contains(Path.GetFileName(statement.File))).ToList();
        Assert.Contains(ours, statement => statement.Name == $"{nameof(SignInSql)}.{nameof(SignInSql.ChangeAddress)}");
        Assert.Contains(ours, statement => statement.CrossesTeams);

        var refused = new List<string>();
        await using var database = cluster.As(TestCluster.Logins.SignIn, errorDetail: true);
        await using var connection = await database.OpenConnectionAsync(cancel);
        foreach (var statement in ours)
        {
            var arguments = statement
                .Arguments.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                .Where(property => property.CanRead && property.GetIndexParameters().Length == 0)
                .Select(property => (property.Name, Type: Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType))
                .ToList();
            if (!arguments.Any(argument => argument.Name.Equals(Transaction.TeamParameter, StringComparison.OrdinalIgnoreCase)))
            {
                arguments.Add((Transaction.TeamParameter, typeof(Guid)));
            }

            await using var transaction = await connection.BeginTransactionAsync(cancel);
            await connection.RunAsync($"set local role {Roles.SignIn}", cancel);
            await using var command = new NpgsqlCommand("explain " + statement.Text, connection);
            foreach (var (name, type) in arguments)
            {
                command.Parameters.Add(new NpgsqlParameter { ParameterName = name, DataTypeName = StatementCheck.SentAs[type], Value = DBNull.Value });
            }

            try
            {
                await command.ExecuteNonQueryAsync(cancel);
            }
            catch (PostgresException refusal)
            {
                refused.Add($"{statement.Name}: {refusal.SqlState} {refusal.MessageText}");
            }

            await transaction.RollbackAsync(cancel);
        }

        return refused;
    }

    /// <summary>
    /// The statements of the sign-in service as they are, on this release's schema and rights:
    /// none is refused. Refused the address, the one statement that writes it is named, and no
    /// other, so that what is planned is what is checked.
    /// </summary>
    [Fact]
    public async Task EveryStatementOfTheSignInServiceIsPlannedUnderItsRole()
    {
        await World.DeployAsync(cluster, Cancel);

        Assert.Empty(await RefusedToTheSignInServiceAsync(cluster, Cancel));

        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync($"revoke update (email) on account.user_account from {Roles.SignIn}", Cancel);
        }

        Assert.Equal(
            [$"{nameof(SignInSql)}.{nameof(SignInSql.ChangeAddress)}: {PostgresErrorCodes.InsufficientPrivilege} permission denied for table user_account"],
            await RefusedToTheSignInServiceAsync(cluster, Cancel)
        );

        // Refused every column, the statements that hold an account's row are named too: holding
        // a row needs the right to change one of its columns, which the four give.
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync($"revoke update on account.user_account from {Roles.SignIn}", Cancel);
        }

        var refused = await RefusedToTheSignInServiceAsync(cluster, Cancel);
        Assert.Equal(
            new[]
            {
                nameof(SignInSql.ChangeAddress),
                nameof(SignInSql.HoldAccount),
                nameof(SignInSql.HoldAccountWhole),
                nameof(SignInSql.RecoverableAccount),
                nameof(SignInSql.ShareAccount),
            }.Select(name => $"{nameof(SignInSql)}.{name}: {PostgresErrorCodes.InsufficientPrivilege} permission denied for table user_account"),
            refused.Order(StringComparer.Ordinal)
        );
    }

    /// <summary>
    /// A right withdrawn is one on a whole table that the list no longer gives whole, or one on a
    /// column, named by its name alone, that the list gives neither whole nor on that column:
    /// given and taken back by one script, it would be made and taken back at every run.
    /// </summary>
    [Fact]
    public void ARightWithdrawnIsOnAWholeTableOrAColumnThatTheListDoesNotGiveThere()
    {
        Assert.NotEmpty(Policies.Withdrawn);
        foreach (var right in Policies.Withdrawn)
        {
            Assert.True(right.Columns is null || (right.Columns.Length > 0 && char.IsLetter(right.Columns[0])), right.ToString());
            Assert.DoesNotContain(
                Policies.TableGrants,
                grant => grant.Role == right.Role && grant.Privilege == right.Privilege && grant.Schema == right.Schema
                    && (grant.Table == right.Table || (grant.Schema == Roles.TeamSchema && Covers(grant.Table, right.Table)))
                    && (
                        grant.Columns is null
                        || (right.Columns is { } column
                            && (grant.Columns == column || (grant.Columns.StartsWith('-') && grant.Columns[1..] != column)))
                    )
            );
        }
    }

    /// <summary>Whether a grant's table, which may stand for several team tables, is the team table named.</summary>
    private static bool Covers(string tables, string table) =>
        tables switch
        {
            Policies.Every => true,
            Policies.Written => !Policies.Unwritten.Contains(table),
            Policies.Open => !Policies.Withheld.Contains(table),
            _ => false,
        };

    /// <summary>
    /// Who may read and who may change each column this release adds, and an invitation's token
    /// hash beside them, by role. An account's birth date and country are the account's: the
    /// sign-in service's alone to read, and no team's role, the guard's or the support reader's;
    /// written when the account is made, and changed by no role but the migrator's. The
    /// invitation's new columns are read as the rest of it is, without its hash; of them the
    /// sign-in service changes only when it was revoked, and the job runner reads only that, to
    /// know an invitation is closed before it clears the address. A membership's are read as the
    /// rest of it.
    /// </summary>
    [Fact]
    public async Task EachNewColumnIsReadAndWrittenByTheRolesNamedAndNoOther()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var look = cluster.AsSuperuser();

        var rights = await look.ScalarAsync<string>(
            """
            select string_agg(line, E'\n' order by position) from (
                select c.position, format('%s: read by %s; changed by %s', c.name,
                    (select string_agg(r, ', ' order by r) from unnest(@roles) r
                        where has_column_privilege(r::name, split_part(c.name, ' ', 1), split_part(c.name, ' ', 2), 'select')),
                    coalesce((select string_agg(r, ', ' order by r) from unnest(@roles) r
                        where has_column_privilege(r::name, split_part(c.name, ' ', 1), split_part(c.name, ' ', 2), 'update')), 'none')) as line
                from unnest(@columns) with ordinality as c (name, position)
            ) lines
            """,
            Cancel,
            ("roles", Roles.All),
            (
                "columns",
                new[]
                {
                    "account.user_account birth_date",
                    "account.user_account country",
                    "account.user_account email",
                    "account.user_account email_verified_at",
                    "account.user_account name",
                    "account.user_account created_at",
                    "team.invitation invited_by",
                    "team.invitation revoked_at",
                    "team.invitation scoped",
                    "team.invitation guardian_consent_at",
                    "team.invitation token_hash",
                    "team.membership guardian_consent_at",
                    "team.membership guardian_consent_by",
                }
            )
        );

        Assert.Equal(
            """
            account.user_account birth_date: read by migrator, signin_role; changed by migrator
            account.user_account country: read by migrator, signin_role; changed by migrator
            account.user_account email: read by migrator, signin_role; changed by migrator, signin_role
            account.user_account email_verified_at: read by migrator, signin_role; changed by migrator, signin_role
            account.user_account name: read by migrator, signin_role; changed by migrator
            account.user_account created_at: read by migrator, signin_role; changed by migrator
            team.invitation invited_by: read by migrator, signin_role, support_role, team_role; changed by migrator
            team.invitation revoked_at: read by migrator, signin_role, support_role, system_role, team_role; changed by migrator, signin_role
            team.invitation scoped: read by migrator, signin_role, support_role, team_role; changed by migrator
            team.invitation guardian_consent_at: read by migrator, signin_role, support_role, team_role; changed by migrator
            team.invitation token_hash: read by migrator, signin_role; changed by migrator
            team.membership guardian_consent_at: read by guard_owner, migrator, signin_role, support_role, team_role; changed by migrator, signin_role
            team.membership guardian_consent_by: read by guard_owner, migrator, signin_role, support_role, team_role; changed by migrator, signin_role
            """.ReplaceLineEndings("\n"),
            rights
        );
    }

    /// <summary>
    /// The sign-in service writes an account's address and its verified time, and is refused every
    /// other column of it: the birth date and the country are written when the account is made,
    /// and no step changes either; of an invitation's new columns it writes
    /// when it was revoked, and is refused the rest: who invited, the scope and the consent are
    /// written as the invitation is made.
    /// </summary>
    [Fact]
    public async Task TheSignInServiceWritesTheColumnsItNeedsAndIsRefusedTheRest()
    {
        var team = await OneTeam();

        await SignIn(async connection =>
        {
            Assert.Equal(1, await connection.RunAsync("update account.user_account set email_verified_at = now() where id = @user", Cancel, ("user", team.User)));
            Assert.Equal(1, await connection.RunAsync("update team.invitation set revoked_at = null where id = @id", Cancel, ("id", team.Invitation)));
        });

        foreach (
            var statement in new[]
            {
                "update account.user_account set name = 'Someone else'",
                "update account.user_account set created_at = now()",
                "update account.user_account set id = uuidv7()",
                "update account.user_account set birth_date = date '2001-04-01'",
                "update account.user_account set country = 'JP'",
                "update team.invitation set invited_by = person_id",
                "update team.invitation set scoped = true",
                "update team.invitation set guardian_consent_at = now()",
            }
        )
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => SignIn(connection => connection.RunAsync(statement, Cancel)));
            Assert.True(refused.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{statement}: {refused.SqlState} {refused.MessageText}");
        }
    }

    /// <summary>
    /// Of a membership the sign-in service changes its role, its scope and a guardian's consent
    /// (a change of role, a hand-over), and of a sign-in when it was ended; every other column of
    /// either it is refused, whoever's row it is (the review before production, P3-1): a
    /// membership is never moved to another account, team or person, nor made a support
    /// membership or given another end, and a sign-in is never given to another account or team,
    /// and its token, view proofs and times are fixed when it is made. The columns named are
    /// every column of the two tables, so that a column a later file adds is named here too.
    /// </summary>
    [Fact]
    public async Task TheSignInServiceChangesAMembershipsRoleScopeAndConsentAndASignInsEndAlone()
    {
        var team = await OneTeam();
        string[] membershipWritten = ["role", "scoped", "guardian_consent_at", "guardian_consent_by"];
        string[] membershipRefused = ["team_id", "id", "person_id", "user_id", "created_at", "ends_at", "support_reason", "by_operator"];
        string[] signInWritten = ["revoked_at"];
        string[] signInRefused =
        [
            "id", "user_id", "team_id", "kind", "credential_hash", "device_name", "asserted_at", "created_at", "expires_at", "view_hash", "view_binding_hash",
        ];
        await using var look = cluster.AsSuperuser();
        string[] membershipColumns = [.. membershipWritten.Concat(membershipRefused).Order(StringComparer.Ordinal)];
        string[] signInColumns = [.. signInWritten.Concat(signInRefused).Order(StringComparer.Ordinal)];
        Assert.Equal(membershipColumns, await look.ScalarAsync<string[]>(ColumnsOf, Cancel, ("table", "team.membership")));
        Assert.Equal(signInColumns, await look.ScalarAsync<string[]>(ColumnsOf, Cancel, ("table", "account.sign_in")));

        await SignIn(async connection =>
        {
            foreach (var column in membershipWritten)
            {
                Assert.Equal(1, await connection.RunAsync($"update team.membership set {column} = {column} where id = @id", Cancel, ("id", team.Membership)));
            }

            Assert.Equal(1, await connection.RunAsync("update account.sign_in set revoked_at = revoked_at where id = @id", Cancel, ("id", team.SignIn)));
        });

        foreach (
            var (table, column, id) in membershipRefused
                .Select(column => ("team.membership", column, team.Membership))
                .Concat(signInRefused.Select(column => ("account.sign_in", column, team.SignIn)))
        )
        {
            var statement = $"update {table} set {column} = {column} where id = @id";
            var refused = await Assert.ThrowsAsync<PostgresException>(() => SignIn(connection => connection.RunAsync(statement, Cancel, ("id", id))));
            Assert.True(
                (refused.SqlState, refused.MessageText) == (PostgresErrorCodes.InsufficientPrivilege, $"permission denied for table {table.Split('.')[1]}"),
                $"{statement}: {refused.SqlState} {refused.MessageText}"
            );
        }
    }

    /// <summary>The columns of a table, by name, in order of name.</summary>
    private const string ColumnsOf = """
        select array_agg(attname::text order by attname::text collate "C") from pg_attribute
        where attrelid = @table::regclass and attnum > 0 and not attisdropped
        """;

    /// <summary>
    /// Each column of a membership and of a sign-in the sign-in service may change is one a
    /// statement of it writes: taken back by hand, the statements that write it are refused, and
    /// no other. Taken back all four of a membership's, the statements that hold a membership's
    /// row are refused too, which holding needs one of them for.
    /// </summary>
    [Fact]
    public async Task EachColumnOfAMembershipAndASignInTheServiceChangesIsWrittenByAStatement()
    {
        await World.DeployAsync(cluster, Cancel);
        Assert.Empty(await RefusedToTheSignInServiceAsync(cluster, Cancel));

        async Task<string[]> RefusedWithout(string columns, string table)
        {
            await using (var hand = cluster.AsSuperuser())
            {
                await hand.RunAsync($"revoke update ({columns}) on {table} from {Roles.SignIn}", Cancel);
            }

            var refused = await RefusedToTheSignInServiceAsync(cluster, Cancel);
            await using (var hand = cluster.AsSuperuser())
            {
                await hand.RunAsync($"grant update ({columns}) on {table} to {Roles.SignIn}", Cancel);
            }

            return [.. refused.Order(StringComparer.Ordinal)];
        }

        static string[] Named(string table, params string[] names) =>
            [.. names.Select(name => $"{nameof(SignInSql)}.{name}: {PostgresErrorCodes.InsufficientPrivilege} permission denied for table {table}")];

        Assert.Equal(
            Named("membership", nameof(SignInSql.ChangeRole), nameof(SignInSql.DemoteOwner), nameof(SignInSql.PromoteToOwner)),
            await RefusedWithout("role", "team.membership")
        );
        Assert.Equal(Named("membership", nameof(SignInSql.ChangeRole), nameof(SignInSql.PromoteToOwner)), await RefusedWithout("scoped", "team.membership"));
        Assert.Equal(Named("membership", nameof(SignInSql.PromoteToOwner)), await RefusedWithout("guardian_consent_at", "team.membership"));
        Assert.Equal(Named("membership", nameof(SignInSql.PromoteToOwner)), await RefusedWithout("guardian_consent_by", "team.membership"));
        Assert.Equal(
            Named("sign_in", nameof(SignInSql.EndSignIn), nameof(SignInSql.EndSignIns), nameof(SignInSql.EndTeamSignIns)),
            await RefusedWithout("revoked_at", "account.sign_in")
        );
        Assert.Equal(
            Named(
                "membership",
                nameof(SignInSql.ChangeRole),
                nameof(SignInSql.DemoteOwner),
                nameof(SignInSql.HoldActingMember),
                nameof(SignInSql.HoldOwnerOfMarkedTeam),
                nameof(SignInSql.HoldTeam),
                nameof(SignInSql.MembershipOfAccountInTeam),
                nameof(SignInSql.OperatorMembershipOfAccountInTeam),
                nameof(SignInSql.PromoteToOwner)
            ),
            await RefusedWithout("role, scoped, guardian_consent_at, guardian_consent_by", "team.membership")
        );
        Assert.Empty(await RefusedToTheSignInServiceAsync(cluster, Cancel));
    }

    /// <summary>
    /// An invitation, a membership and an account of a shape that means nothing are refused by
    /// the tables: an owner's invitation or membership scoped or carrying a guardian's consent
    /// (the owner is 18 at least), a member's invitation that names no inviter (only the
    /// operator's names none, and the operator invites only an owner), an invitation both accepted
    /// and revoked, a consent that names who confirmed it and not when, an admin's invitation or
    /// membership scoped (0007; #433, ruling 103), a birth date before 1900,
    /// a country that is not two upper-case letters.
    /// </summary>
    [Theory]
    [InlineData("update team.invitation set scoped = true", "invitation_owner_shape")]
    [InlineData("update team.invitation set guardian_consent_at = now()", "invitation_owner_shape")]
    [InlineData("update team.invitation set role = 'viewer'", "invitation_inviter")]
    [InlineData("update team.invitation set revoked_at = now()", "invitation_accepted_or_revoked")]
    [InlineData("update team.membership set guardian_consent_at = now()", "membership_owner_consent")]
    [InlineData("update team.membership set guardian_consent_by = person_id", "membership_guardian_consent_shape")]
    [InlineData("update team.invitation set role = 'admin', invited_by = person_id, scoped = true", "invitation_admin_unscoped")]
    [InlineData("update team.membership set role = 'admin', scoped = true", "membership_admin_unscoped")]
    [InlineData("update account.user_account set birth_date = date '1899-12-31'", "user_account_birth_date_floor")]
    [InlineData("update account.user_account set country = 'jp'", "user_account_country_code")]
    [InlineData("update account.user_account set country = 'JPN'", "user_account_country_code")]
    [InlineData("update account.user_account set country = ''", "user_account_country_code")]
    public async Task AnInvitationOrAnAccountOfAShapeThatMeansNothingIsRefused(string statement, string constraint)
    {
        await OneTeam();
        await using var look = cluster.AsSuperuser();

        var refused = await Assert.ThrowsAsync<PostgresException>(() => look.RunAsync(statement, Cancel));

        Assert.Equal((PostgresErrorCodes.CheckViolation, constraint), (refused.SqlState, refused.ConstraintName));
    }

    /// <summary>
    /// What those checks leave open: an invitation to a member that is scoped, carries a guardian's
    /// consent and names who invited, revoked while it is pending; a member's consent, with who
    /// confirmed it or without; an account's birth date from 1900 on, and its country; and each
    /// left empty.
    /// </summary>
    [Fact]
    public async Task AMembersInvitationAndAnAccountsBirthDateAndCountryAreTakenAsWritten()
    {
        var team = await OneTeam();
        var (membership, _) = await World.AddMemberAsync(cluster, team, "A young driver", "driver", Cancel);
        var invitation = Guid.CreateVersion7();

        await SignIn(async connection =>
        {
            await connection.RunAsync(
                """
                insert into team.invitation (team_id, id, email, role, invited_by, token_hash, expires_at, scoped, guardian_consent_at)
                values (@team, @id, 'driver@alpha.example', 'driver', @by, @hash, now() + interval '7 days', true, now())
                """,
                Cancel,
                ("team", team.Team),
                ("id", invitation),
                ("by", team.Person),
                ("hash", World.MadeUp())
            );
            await connection.RunAsync("update team.invitation set revoked_at = now() where id = @id", Cancel, ("id", invitation));
            await connection.RunAsync("update team.membership set guardian_consent_at = now() where id = @id", Cancel, ("id", membership));
            await connection.RunAsync("update team.membership set guardian_consent_by = @by where id = @id", Cancel, ("by", team.Person), ("id", membership));
            await connection.RunAsync(
                """
                insert into account.user_account (id, email, birth_date, country) values
                    (uuidv7(), 'born-1900@example.com', date '1900-01-01', 'US'),
                    (uuidv7(), 'born-2013@example.com', date '2013-12-15', 'US'),
                    (uuidv7(), 'none-declared@example.com', null, null)
                """,
                Cancel
            );
        });

        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            $"{team.Person} t",
            await look.ScalarAsync<string>(
                "select format('%s %s', guardian_consent_by, guardian_consent_at is not null) from team.membership where id = @id",
                Cancel,
                ("id", membership)
            )
        );
        Assert.Equal(
            $"{team.Person} t t t driver@alpha.example",
            await look.ScalarAsync<string>(
                "select format('%s %s %s %s %s', invited_by, scoped, guardian_consent_at is not null, revoked_at is not null, email) from team.invitation where id = @id",
                Cancel,
                ("id", invitation)
            )
        );
    }

    /// <summary>
    /// A driver's invitation of the team, written as the members tool will write it, naming a
    /// person of its own and the owner as who invited, with the id <paramref name="id"/> if one is
    /// given; then changed by <paramref name="change"/>, if any.
    /// </summary>
    private async Task<(Guid Invitation, Guid Person, byte[] Link)> DriverInvitationAsync(
        TeamOf team,
        string address,
        string? change = null,
        Guid? id = null
    )
    {
        var (invitation, person, link) = (id ?? Guid.CreateVersion7(), Guid.CreateVersion7(), World.MadeUp());
        await SignIn(async connection =>
        {
            await connection.RunAsync("insert into team.person (team_id, id, name) values (@team, @id, 'A driver')", Cancel, ("team", team.Team), ("id", person));
            await connection.RunAsync(
                """
                insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
                values (@team, @id, @email, 'driver', @person, @by, @hash, now() + interval '7 days')
                """,
                Cancel,
                ("team", team.Team),
                ("id", invitation),
                ("email", address),
                ("person", person),
                ("by", team.Person),
                ("hash", link)
            );
        });
        if (change is not null)
        {
            await ChangeAsync(invitation, change);
        }

        return (invitation, person, link);
    }

    /// <summary>An invitation changed by hand, as only a later release will change one.</summary>
    private async Task ChangeAsync(Guid invitation, string change)
    {
        await using var hand = cluster.AsSuperuser();
        Assert.Equal(1, await hand.ScalarAsync<long>($"with changed as (update team.invitation set {change} where id = @id returning 1) select count(*) from changed", Cancel, ("id", invitation)));
    }

    private static Task<InvitationOpening> OpenAsync(SignInDatabase signIn, InvitationKey key) =>
        signIn.OpenInvitationAsync(
            key,
            DateTimeOffset.UtcNow.AddMinutes(5),
            (registrant, _) => Task.FromResult(new RegistrationCeremony("{}", registrant.Account.ToString("D"))),
            World.NoSignIn,
            Cancel
        );

    private static Task<InvitationAcceptance> AcceptAsync(SignInDatabase signIn, InvitationKey key, Guid ceremony) =>
        signIn.AcceptInvitationAsync(
            key,
            ceremony,
            World.Adult,
            World.Today,
            (state, _) => Task.FromResult<VerifiedPasskey?>(World.NewPasskey(Guid.Parse(state), RandomNumberGenerator.GetBytes(16))),
            World.NoAssertion,
            new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
            Cancel
        );

    /// <summary>
    /// An acceptance answered with another team's link is refused: the ceremony was opened for one
    /// team's invitation, and the link names another team's, whether that one has an id of its own
    /// or the same id (an invitation's id is its team's alone: the table's key is the team and the
    /// id, so only the team tells the two apart). The ceremony is used and nothing else is written:
    /// no account, no membership, both invitations still pending.
    /// </summary>
    [Theory]
    [InlineData("an id of its own")]
    [InlineData("the same id")]
    public async Task AnAcceptanceAnsweredWithAnotherTeamsLinkIsRefused(string bravosId)
    {
        await World.DeployAsync(cluster, Cancel);
        var a = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var b = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var signIn = new SignInDatabase(database);

        var (alphas, alphasPerson, alphasLink) = await DriverInvitationAsync(a, "driver@alpha.example");
        var (bravos, bravosPerson, bravosLink) = await DriverInvitationAsync(
            b,
            "driver@bravo.example",
            id: bravosId == "the same id" ? alphas : null
        );
        Assert.Equal(bravosId == "the same id", alphas == bravos);
        var opened = Assert.IsType<InvitationOpening.Opened>(await OpenAsync(signIn, new InvitationKey(a.Team, alphasLink)));

        Assert.IsType<InvitationAcceptance.Refused>(await AcceptAsync(signIn, new InvitationKey(b.Team, bravosLink), opened.Ceremony));

        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            "accounts 0, memberships 0, invitations pending 2; ceremony used",
            await look.ScalarAsync<string>(
                """
                select format('accounts %s, memberships %s, invitations pending %s; ceremony %s',
                    (select count(*) from account.user_account where email in ('driver@alpha.example', 'driver@bravo.example')),
                    (select count(*) from team.membership where person_id in (@alphasPerson, @bravosPerson)),
                    (select count(*) from team.invitation
                        where ((team_id = @alpha and id = @alphas) or (team_id = @bravo and id = @bravos)) and accepted_at is null and email is not null),
                    (select case when used_at is null then 'unused' else 'used' end from account.webauthn_ceremony where id = @ceremony))
                """,
                Cancel,
                ("alphasPerson", alphasPerson),
                ("bravosPerson", bravosPerson),
                ("alpha", a.Team),
                ("alphas", alphas),
                ("bravo", b.Team),
                ("bravos", bravos),
                ("ceremony", opened.Ceremony)
            )
        );
    }

    /// <summary>
    /// An invitation revoked is not accepted: its link does not open, and one opened before it was
    /// revoked is refused at the acceptance, the ceremony used and nothing else written. (One that
    /// is scoped or carries a guardian's consent is accepted, and both arrive on the membership:
    /// <see cref="DeclareAgeTests"/>.)
    /// </summary>
    [Theory]
    [InlineData("revoked_at = now()")]
    public async Task ARevokedInvitationIsNotAccepted(string change)
    {
        var a = await OneTeam();
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var signIn = new SignInDatabase(database);

        var (_, _, changedFirst) = await DriverInvitationAsync(a, "first@alpha.example", change);
        Assert.IsType<InvitationOpening.Refused>(await OpenAsync(signIn, new InvitationKey(a.Team, changedFirst)));

        var (invitation, person, link) = await DriverInvitationAsync(a, "driver@alpha.example");
        var key = new InvitationKey(a.Team, link);
        var opened = Assert.IsType<InvitationOpening.Opened>(await OpenAsync(signIn, key));
        await ChangeAsync(invitation, change);
        Assert.IsType<InvitationAcceptance.Refused>(await AcceptAsync(signIn, key, opened.Ceremony));

        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            "accounts 0, memberships 0, invitation not accepted, driver@alpha.example; ceremony used",
            await look.ScalarAsync<string>(
                """
                select format('accounts %s, memberships %s, invitation %s, %s; ceremony %s',
                    (select count(*) from account.user_account where email = 'driver@alpha.example'),
                    (select count(*) from team.membership where person_id = @person),
                    (select case when accepted_at is null then 'not accepted' else 'accepted' end from team.invitation where id = @id),
                    (select email from team.invitation where id = @id),
                    (select case when used_at is null then 'unused' else 'used' end from account.webauthn_ceremony where id = @ceremony))
                """,
                Cancel,
                ("person", person),
                ("id", invitation),
                ("ceremony", opened.Ceremony)
            )
        );

        // The acceptance's own update refuses it too, should the read before it be passed.
        await SignIn(async connection =>
            Assert.Equal(
                0,
                await connection.RunAsync(SignInSql.CloseInvitation.Text, Cancel, ("team", a.Team), ("Invitation", invitation))
            )
        );
    }

    /// <summary>
    /// The release before this one knows no revocation: its acceptance of a revoked invitation,
    /// its own update sent as it was, is refused by the table, and nothing of it is left.
    /// </summary>
    [Fact]
    public async Task AnInvitationRevokedIsNotAcceptedByTheReleaseThatKnowsNoRevocation()
    {
        var a = await OneTeam();
        var (invitation, _, _) = await DriverInvitationAsync(a, "driver@alpha.example", "revoked_at = now()");

        var refused = await Assert.ThrowsAsync<PostgresException>(() =>
            SignIn(connection =>
                connection.RunAsync(
                    """
                    update team.invitation set accepted_at = now(), email = null
                    where team_id = @team and id = @Invitation and accepted_at is null and expires_at > now()
                        and email is not null and person_id is not null
                    returning old.email, role, person_id
                    """,
                    Cancel,
                    ("team", a.Team),
                    ("Invitation", invitation)
                )
            )
        );

        Assert.Equal((PostgresErrorCodes.CheckViolation, "invitation_accepted_or_revoked"), (refused.SqlState, refused.ConstraintName));
        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            "revoked, not accepted, driver@alpha.example",
            await look.ScalarAsync<string>(
                "select format('%s, %s, %s', case when revoked_at is not null then 'revoked' end, case when accepted_at is null then 'not accepted' end, email) from team.invitation where id = @id",
                Cancel,
                ("id", invitation)
            )
        );
    }

    /// <summary>
    /// Who invited and who confirmed a guardian's consent are plain ids: the database holds
    /// neither to a person of the team (the sign-in service takes it from the acting account's own
    /// membership), so one of another team's, or one made up, is taken as written. Deleting that
    /// person, as the web server may, leaves both on their rows, naming nothing, and writes no
    /// membership: the membership's audit rows are its making and the consent's, by the sign-in
    /// service, and none in the web server's name, whatever the web server says of itself.
    /// </summary>
    [Fact]
    public async Task WhoInvitedOrConfirmedIsAPlainIdThatADeletedPersonLeavesOnTheRow()
    {
        var a = await OneTeam();
        var b = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var (membership, _) = await World.AddMemberAsync(cluster, a, "A young driver", "driver", Cancel);
        var (confirmer, invitation) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        foreach (var other in new[] { b.Person, Guid.CreateVersion7() })
        {
            await SignIn(async connection =>
            {
                await connection.RunAsync(
                    """
                    insert into team.invitation (team_id, email, role, invited_by, token_hash, expires_at)
                    values (@team, 'friend@alpha.example', 'viewer', @by, @hash, now() + interval '7 days')
                    """,
                    Cancel,
                    ("team", a.Team),
                    ("by", other),
                    ("hash", World.MadeUp())
                );
                await connection.RunAsync(
                    "update team.membership set guardian_consent_at = now(), guardian_consent_by = @by where id = @id",
                    Cancel,
                    ("by", other),
                    ("id", membership)
                );
            });
        }

        // A person of the team with no membership of their own (an admin who has since left),
        // who invited someone and confirmed the young driver's consent.
        await SignIn(async connection =>
        {
            await connection.RunAsync("insert into team.person (team_id, id, name) values (@team, @id, 'A former admin')", Cancel, ("team", a.Team), ("id", confirmer));
            await connection.RunAsync(
                """
                insert into team.invitation (team_id, id, email, role, invited_by, token_hash, expires_at)
                values (@team, @id, 'friend@alpha.example', 'viewer', @by, @hash, now() + interval '7 days')
                """,
                Cancel,
                ("team", a.Team),
                ("id", invitation),
                ("by", confirmer),
                ("hash", World.MadeUp())
            );
            await connection.RunAsync(
                "update team.membership set guardian_consent_at = now(), guardian_consent_by = @by where id = @id",
                Cancel,
                ("by", confirmer),
                ("id", membership)
            );
        });
        await using var look = cluster.AsSuperuser();
        const string Audited = "select count(*) from team.audit_outbox where team_id = @team and target_id = @membership";
        var audited = await look.ScalarAsync<long>(Audited, Cancel, ("team", a.Team), ("membership", membership));

        // As the web server, entered for the team, saying it is the operator: a person is its to delete.
        await using (var server = cluster.As(TestCluster.Logins.Server, errorDetail: true))
        await using (var connection = await server.OpenConnectionAsync(Cancel))
        await using (var transaction = await connection.BeginTransactionAsync(Cancel))
        {
            await World.EnterAsync(connection, a.Hash, Cancel);
            await connection.RunAsync(
                "select set_config('audit.actor_kind', 'operator', true), set_config('audit.actor_id', @actor, true)",
                Cancel,
                ("actor", Guid.CreateVersion7().ToString())
            );
            Assert.Equal(1, await connection.RunAsync("delete from team.person where id = @id", Cancel, ("id", confirmer)));
            await transaction.CommitAsync(Cancel);
        }

        Assert.Equal(
            $"invitation {confirmer}; membership {confirmer} t; person gone",
            await look.ScalarAsync<string>(
                """
                select format('invitation %s; membership %s %s; person %s',
                    (select invited_by from team.invitation where id = @invitation),
                    (select guardian_consent_by from team.membership where id = @membership),
                    (select guardian_consent_at is not null from team.membership where id = @membership),
                    case when exists (select from team.person where id = @confirmer) then 'kept' else 'gone' end)
                """,
                Cancel,
                ("invitation", invitation),
                ("membership", membership),
                ("confirmer", confirmer)
            )
        );
        Assert.Equal(audited, await look.ScalarAsync<long>(Audited, Cancel, ("team", a.Team), ("membership", membership)));
        Assert.Equal(
            0,
            await look.ScalarAsync<long>("select count(*) from team.audit_outbox where actor_kind = 'operator' and action <> 'team made'", Cancel)
        );
    }

    /// <summary>
    /// A membership's audit row says who acted as the sign-in service says it for the
    /// transaction, and nothing any other role says: as the web server's role (given, for this
    /// transaction only, the right to write a membership, which it has not) or the migrator's, the
    /// row names that database role and no actor id, whatever the role has set.
    /// </summary>
    [Theory]
    [InlineData(Roles.SignIn, "user | {actor}")]
    [InlineData(Roles.Team, "database role team_role | -")]
    [InlineData(Roles.Migrator, "database role migrator | -")]
    public async Task OnlyTheSignInServiceSaysWhoActedOnAMembership(string role, string expected)
    {
        var a = await OneTeam();
        var (membership, _) = await World.AddMemberAsync(cluster, a, "A driver", "driver", Cancel);
        var actor = Guid.CreateVersion7();
        const string Say = "select set_config('audit.actor_kind', 'user', true), set_config('audit.actor_id', @actor, true)";
        const string Write = "update team.membership set scoped = true where id = @id";
        const string Said =
            "select concat_ws(' | ', actor_kind, coalesce(actor_id::text, '-')) from team.audit_outbox where target_id = @id and action = 'membership changed'";
        string written;
        await using var look = cluster.AsSuperuser();
        if (role == Roles.Team)
        {
            await using var connection = await look.OpenConnectionAsync(Cancel);
            await using var transaction = await connection.BeginTransactionAsync(Cancel);
            await connection.RunAsync($"grant update on team.membership to {Roles.Team}", Cancel);
            await World.EnterAsync(connection, a.Hash, Cancel);
            await connection.RunAsync(Say, Cancel, ("actor", actor.ToString()));
            Assert.Equal(1, await connection.RunAsync(Write, Cancel, ("id", membership)));
            await connection.RunAsync("reset role", Cancel);
            written = await connection.ScalarAsync<string>(Said, Cancel, ("id", membership));
            await transaction.RollbackAsync(Cancel);
        }
        else
        {
            var login = role == Roles.SignIn ? TestCluster.Logins.SignIn : TestCluster.Logins.Migrator;
            await World.AsAsync(
                cluster,
                login,
                role,
                async connection =>
                {
                    await connection.RunAsync(Say, Cancel, ("actor", actor.ToString()));
                    Assert.Equal(1, await connection.RunAsync(Write, Cancel, ("id", membership)));
                },
                Cancel
            );
            written = await look.ScalarAsync<string>(Said, Cancel, ("id", membership));
        }

        Assert.Equal(expected.Replace("{actor}", actor.ToString(), StringComparison.Ordinal), written);
    }

    /// <summary>
    /// A membership's audit row says its guardian's consent, when it was confirmed and by whom, so
    /// that a consent given and a consent lost are both in the log.
    /// </summary>
    [Fact]
    public async Task AMembershipsAuditRowSaysItsGuardiansConsent()
    {
        var a = await OneTeam();
        var (membership, user) = await World.AddMemberAsync(cluster, a, "A young driver", "driver", Cancel);
        await using var look = cluster.AsSuperuser();
        var person = await look.ScalarAsync<Guid>("select person_id from team.membership where id = @id", Cancel, ("id", membership));
        await SignIn(connection =>
            connection.RunAsync(
                "update team.membership set guardian_consent_at = timestamptz '2026-12-01 09:30:00+00', guardian_consent_by = @by where id = @id",
                Cancel,
                ("by", a.Person),
                ("id", membership)
            )
        );
        await SignIn(connection => connection.RunAsync("update team.membership set guardian_consent_at = null, guardian_consent_by = null where id = @id", Cancel, ("id", membership)));

        Assert.Equal(
            $"""
            membership made | user {user}, person {person}, role driver
            membership changed | user {user}, person {person}, role driver, guardian's consent {await look.ScalarAsync<string>("select timestamptz '2026-12-01 09:30:00+00'::text", Cancel)}, confirmed by {a.Person}
            membership changed | user {user}, person {person}, role driver
            """.ReplaceLineEndings("\n"),
            await look.ScalarAsync<string>(
                "select string_agg(concat_ws(' | ', action, detail), E'\n' order by id) from team.audit_outbox where target_id = @id",
                Cancel,
                ("id", membership)
            )
        );
    }

    /// <summary>
    /// A purge of a team whose invitations and memberships name the people who invited and
    /// confirmed leaves nothing of the team, and the other team's rows as they were.
    /// </summary>
    [Fact]
    public async Task APurgeOfATeamWhoseRowsNameWhoInvitedAndConfirmedLeavesNothing()
    {
        var a = await OneTeam();
        var b = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var (membership, _) = await World.AddMemberAsync(cluster, a, "A young driver", "driver", Cancel);
        await SignIn(async connection =>
        {
            await connection.RunAsync(
                """
                insert into team.invitation (team_id, email, role, invited_by, token_hash, expires_at, scoped, guardian_consent_at)
                values (@team, 'friend@alpha.example', 'driver', @by, @hash, now() + interval '7 days', true, now())
                """,
                Cancel,
                ("team", a.Team),
                ("by", a.Person),
                ("hash", World.MadeUp())
            );
            await connection.RunAsync(
                "update team.membership set guardian_consent_at = now(), guardian_consent_by = @by where id = @id",
                Cancel,
                ("by", a.Person),
                ("id", membership)
            );
        });
        await using var look = cluster.AsSuperuser();
        var tables = await World.TeamTablesAsync(look, Cancel);
        const string Rows = "select coalesce(string_agg(t::text, E'\\n' order by t::text), '') from team.{0} t where team_id = @team";
        var others = new List<string>();
        foreach (var table in tables)
        {
            others.Add(await look.ScalarAsync<string>(string.Format(Rows, table), Cancel, ("team", b.Team)));
        }

        await World.AsAsync(
            cluster,
            TestCluster.Logins.Migrator,
            Roles.Migrator,
            async connection => Assert.Equal(1, await connection.RunAsync("delete from team.team where team_id = @team", Cancel, ("team", a.Team))),
            Cancel
        );

        for (var i = 0; i < tables.Length; i++)
        {
            Assert.Equal("", await look.ScalarAsync<string>(string.Format(Rows, tables[i]), Cancel, ("team", a.Team)));
            Assert.Equal(others[i], await look.ScalarAsync<string>(string.Format(Rows, tables[i]), Cancel, ("team", b.Team)));
        }
    }
}
