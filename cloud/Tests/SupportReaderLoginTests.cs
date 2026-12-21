using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class SupportReaderLoginTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly Logins Logins = TestCluster.Logins;

    private const string Second = "second@example.com";
    private const string RolesUnchanged = "The roles are as the script says. Nothing changed.";
    private const string PoliciesUnchanged = "The grants and policies are as the policy script says. Nothing changed.";
    private const string ByHand = "The roles were not as the last run left them, and the script has not changed: ";

    private async Task<(bool Passed, List<string> Lines)> RunGuard()
    {
        var said = new List<string>();
        await using var setup = cluster.As(Logins.Setup, errorDetail: true);
        var passed = await Guard.RunAsync(setup, Logins, TestCluster.Admin, said.Add, Cancel);
        return (passed, [.. said.Where(line => !line.StartsWith("found: ", StringComparison.Ordinal))]);
    }

    private async Task<List<string>> Migrate()
    {
        var said = new List<string>();
        await using var migrator = cluster.As(Logins.Migrator, TimeSpan.Zero, errorDetail: true);
        await Migrator.RunAsync(migrator, MigrationFile.Shipped(), Logins, TestCluster.Admin, said.Add, Cancel);
        return said;
    }

    private async Task NothingToChange()
    {
        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesUnchanged], guard.Lines);
        Assert.Equal(
            [
                "The grants and policies are as the policy script says.",
                "The catalog test passed.",
                $"The database is at version {MigrationFile.Shipped().Count}, as the files are.",
            ],
            await Migrate()
        );
    }

    private async Task<string> Dressing(string login)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<string>(
            """
            select format('holds %s; %s; limit %s; connect %s; %s',
                (select string_agg(format('%s (set %s, inherit %s, admin %s)', r.rolname, am.set_option, am.inherit_option, am.admin_option),
                    ', ' order by r.rolname)
                 from pg_auth_members am join pg_roles r on r.oid = am.roleid where am.member = m.oid),
                case when m.rolinherit then 'inherit' else 'noinherit' end,
                m.rolconnlimit,
                has_database_privilege(m.oid, current_database(), 'connect'),
                case when exists (
                    select from pg_database d cross join lateral aclexplode(d.datacl) a
                    where d.datname = current_database() and a.grantee = m.oid
                ) then 'a right of its own' else 'no right of its own' end)
            from pg_roles m where m.rolname = @login
            """,
            Cancel,
            ("login", login)
        );
    }

    private const string Undressed =
        "holds cloudsqliamuser (set t, inherit t, admin f); inherit; limit -1; connect t; no right of its own";

    private static readonly string Dressed =
        $"holds cloudsqliamuser (set t, inherit t, admin f), {Roles.Support} (set t, inherit f, admin f); "
        + $"noinherit; limit {ConnectionBudget.SupportReader}; connect t; no right of its own";

    private static readonly string HeldOnly =
        $"holds cloudsqliamuser (set t, inherit t, admin f); noinherit; limit {ConnectionBudget.SupportReader}; "
        + "connect t; no right of its own";

    private async Task ConnectsAndReachesNothing(string login)
    {
        await using var person = cluster.As(login);
        Assert.Equal(login, await person.ScalarAsync<string>("select session_user::text", Cancel));
        foreach (
            var statement in new[]
            {
                "select count(*) from team.person",
                "select count(*) from account.sign_in",
                "select guard.support_team_id()",
                $"set role {Roles.Support}",
                $"set role {Roles.Team}",
            }
        )
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => person.RunAsync(statement, Cancel));
            Assert.True(refused.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{login}, {statement}: {refused.SqlState}");
        }
    }

    private static string[] Restricted(string login) =>
        [
            $"each login has its connection limit: alter role \"{login}\" connection limit {ConnectionBudget.SupportReader}",
            $"no login but the setup's inherits from a role it is given: alter role \"{login}\" noinherit",
        ];

    [Fact]
    public async Task WithoutCloudSqlsRoleForPeopleADeployGoesThroughAndTheReaderIsNobody()
    {
        await cluster.ResetAsync(Cancel);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync($"drop role {Catalog.PersonLogins}", Cancel);
        }

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        var lines = await Migrate();
        Assert.Equal("The catalog test passed.", lines[^2]);

        await NothingToChange();
        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            "members of support_role: none",
            await look.ScalarAsync<string>(
                $"""
                select 'members of support_role: ' || coalesce(string_agg(m.rolname, ', ' order by m.rolname), 'none')
                from pg_auth_members am join pg_roles m on m.oid = am.member
                where am.roleid = '{Roles.Support}'::regrole and m.rolname <> '{TestCluster.Admin}'
                """,
                Cancel
            )
        );
    }

    [Fact]
    public async Task TwoPersonsLoginsGetNothingAndStopTheReleaseUntilOneIsRemoved()
    {
        await World.DeployAsync(cluster, Cancel);
        await cluster.AddReaderAsync(Cancel);
        await cluster.AddReaderAsync(Cancel, Second);

        var guard = await RunGuard();

        Assert.False(guard.Passed);
        string[] restricted = [.. Restricted(TestCluster.Reader), .. Restricted(Second)];
        Assert.Equal(
            [.. restricted.Order(StringComparer.Ordinal)],
            guard.Lines[..^2].Order(StringComparer.Ordinal)
        );
        Assert.Equal(
            $"{ByHand}4 change(s) made by hand are put back. This run stops; start it again.",
            guard.Lines[^2]
        );
        Assert.Equal((HeldOnly, HeldOnly), (await Dressing(TestCluster.Reader), await Dressing(Second)));
        await ConnectsAndReachesNothing(TestCluster.Reader);
        await ConnectsAndReachesNothing(Second);
        Assert.Equal([RolesUnchanged, PoliciesUnchanged], (await RunGuard()).Lines);

        var refused = await Assert.ThrowsAsync<MigrationException>(Migrate);

        Assert.StartsWith("The catalog test refuses the database as this release leaves it, on ", refused.Message);
        Assert.Contains(
            $"a role in cloudsqliamuser that is not the support reader's one login: \"{TestCluster.Reader}\", one of 2",
            refused.Message
        );
        Assert.Contains($"\"{Second}\", one of 2", refused.Message);

        // The second is removed by hand, as Cloud SQL's API would: the one left is the reader,
        // and dressing it is a hand's change under the recorded script.
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync($"drop role \"{Second}\"", Cancel);
        }

        var next = await RunGuard();

        Assert.False(next.Passed);
        Assert.Equal(
            [
                $"each login can become its role, and inherits nothing from it: grant {Roles.Support} to \"{TestCluster.Reader}\" "
                    + "with set true, inherit false, admin false",
                $"{ByHand}1 change(s) made by hand are put back. This run stops; start it again.",
                PoliciesUnchanged,
            ],
            next.Lines
        );
        Assert.Equal(Dressed, await Dressing(TestCluster.Reader));
        await NothingToChange();
    }

    [Fact]
    public async Task ASecondPersonsLoginBesideADressedReaderTakesTheSupportRoleBack()
    {
        await World.DeployAsync(cluster, Cancel, reader: true);
        Assert.Equal(Dressed, await Dressing(TestCluster.Reader));
        await cluster.AddReaderAsync(Cancel, Second);

        var guard = await RunGuard();

        Assert.False(guard.Passed);
        Assert.Equal(
            [
                $"nobody holds a role of ours but its login and the setup's role, each in its one way: revoke {Roles.Support} "
                    + $"from \"{TestCluster.Reader}\" granted by {TestCluster.Admin}",
                .. Restricted(Second),
                $"{ByHand}3 change(s) made by hand are put back. This run stops; start it again.",
                PoliciesUnchanged,
            ],
            guard.Lines
        );
        Assert.Equal((HeldOnly, HeldOnly), (await Dressing(TestCluster.Reader), await Dressing(Second)));
        await ConnectsAndReachesNothing(TestCluster.Reader);
        await ConnectsAndReachesNothing(Second);

        Assert.Equal([RolesUnchanged, PoliciesUnchanged], (await RunGuard()).Lines);
        var refusedRelease = await Assert.ThrowsAsync<MigrationException>(Migrate);
        Assert.Contains($"\"{Second}\", one of 2", refusedRelease.Message);

        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync($"drop role \"{Second}\"", Cancel);
        Assert.False((await RunGuard()).Passed);
        Assert.Equal(Dressed, await Dressing(TestCluster.Reader));
        await NothingToChange();
    }

    // What another member of the admin role might give the reader's login, each put back by the guard with the
    // line given, so that the reader holds the support role, taken inside a transaction, and nothing else. (What
    // only a superuser could give, such as passing row-level security, the guard cannot take back: it stops with
    // the database's refusal, as for any login of ours. A role the guard does not know is the catalog test's,
    // below.)
    public static readonly TheoryData<string, string[]> GivenByHand = new()
    {
        {
            $"grant {Roles.Team} to \"{TestCluster.Reader}\"",
            [
                $"nobody holds a role of ours but its login and the setup's role, each in its one way: revoke {Roles.Team} "
                    + $"from \"{TestCluster.Reader}\" granted by ",
            ]
        },
        {
            // Its own role, inherited: the login would read with no transaction to enter in.
            $"grant {Roles.Support} to \"{TestCluster.Reader}\" with inherit true",
            [
                $"nobody holds a role of ours but its login and the setup's role, each in its one way: revoke {Roles.Support} "
                    + $"from \"{TestCluster.Reader}\" granted by {TestCluster.Admin}",
                $"each login can become its role, and inherits nothing from it: grant {Roles.Support} to \"{TestCluster.Reader}\" "
                    + "with set true, inherit false, admin false",
            ]
        },
        {
            $"grant {Roles.Support} to \"{TestCluster.Reader}\" with admin true",
            [
                $"nobody holds a role of ours but its login and the setup's role, each in its one way: revoke {Roles.Support} "
                    + $"from \"{TestCluster.Reader}\" granted by {TestCluster.Admin}",
                $"each login can become its role, and inherits nothing from it: grant {Roles.Support} to \"{TestCluster.Reader}\" "
                    + "with set true, inherit false, admin false",
            ]
        },
        {
            $"alter role \"{TestCluster.Reader}\" inherit",
            [$"no login but the setup's inherits from a role it is given: alter role \"{TestCluster.Reader}\" noinherit"]
        },
        {
            $"alter role \"{TestCluster.Reader}\" connection limit 5",
            [$"each login has its connection limit: alter role \"{TestCluster.Reader}\" connection limit {ConnectionBudget.SupportReader}"]
        },
        {
            $"alter role \"{TestCluster.Reader}\" set role = '{Roles.Support}'",
            [$"each login has exactly its listed settings: alter role \"{TestCluster.Reader}\" reset all"]
        },
        {
            $"grant connect on database {TestCluster.Database} to \"{TestCluster.Reader}\"",
            [
                $"no person's login holds a right on the database by name: revoke all on database {TestCluster.Database} "
                    + $"from \"{TestCluster.Reader}\"",
            ]
        },
        {
            $"grant temporary on database {TestCluster.Database} to \"{TestCluster.Reader}\"",
            [
                $"no person's login holds a right on the database by name: revoke all on database {TestCluster.Database} "
                    + $"from \"{TestCluster.Reader}\"",
            ]
        },
        {
            $"alter role \"{TestCluster.Reader}\" createrole",
            [$"no login but the setup's can make a role or a database, or pass row-level security: alter role \"{TestCluster.Reader}\" nocreaterole"]
        },
    };

    [Theory]
    [MemberData(nameof(GivenByHand))]
    public async Task WhatAHandGivesTheReadersLoginIsPutBack(string planted, string[] putBack)
    {
        await World.DeployAsync(cluster, Cancel, reader: true);
        Assert.Equal(Dressed, await Dressing(TestCluster.Reader));
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync($"set role {TestCluster.Admin}; {planted}", Cancel);
        }

        var guard = await RunGuard();

        Assert.False(guard.Passed);
        Assert.True(putBack.Length == guard.Lines.Count - 2, string.Join("\n", guard.Lines));
        foreach (var (line, expected) in guard.Lines.Zip(putBack))
        {
            Assert.StartsWith(expected, line);
        }

        Assert.StartsWith(ByHand, guard.Lines[^2]);
        Assert.Equal(Dressed, await Dressing(TestCluster.Reader));
        await NothingToChange();
    }

    [Fact]
    public async Task ASettingTheReaderStoresOnItsOwnLoginIsPutBackAndStopsTheNextRunOnce()
    {
        await World.DeployAsync(cluster, Cancel, reader: true);
        await using (var reader = cluster.As(TestCluster.Reader))
        {
            await reader.RunAsync("alter role current_user set default_transaction_isolation = 'serializable'", Cancel);
            var refused = await Assert.ThrowsAsync<PostgresException>(() => reader.RunAsync("alter role current_user inherit", Cancel));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }

        var guard = await RunGuard();

        Assert.False(guard.Passed);
        Assert.Equal(
            [
                $"each login has exactly its listed settings: alter role \"{TestCluster.Reader}\" reset all",
                $"{ByHand}1 change(s) made by hand are put back. This run stops; start it again.",
                PoliciesUnchanged,
            ],
            guard.Lines
        );
        await NothingToChange();
    }

    [Theory]
    [InlineData(
        $"grant pg_read_all_data to \"{TestCluster.Reader}\"",
        $"a role a person's login holds beside cloudsqliamuser and support_role: \"{TestCluster.Reader}\" holds pg_read_all_data"
    )]
    [InlineData(
        "grant pg_read_all_data to cloudsqliamuser",
        "a role held by cloudsqliamuser, which the support reader's login is in: pg_read_all_data"
    )]
    public async Task ARoleTheGuardDoesNotKnowGivenToTheReaderStopsTheRelease(string planted, string finding)
    {
        await World.DeployAsync(cluster, Cancel, reader: true);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(planted, Cancel);
        }

        Assert.Equal([RolesUnchanged, PoliciesUnchanged], (await RunGuard()).Lines);
        var refused = await Assert.ThrowsAsync<MigrationException>(Migrate);

        Assert.Contains(finding, refused.Message);
    }

    [Fact]
    public async Task ALoginOfOursInTheRoleForPeopleIsNotTheReader()
    {
        await World.DeployAsync(cluster, Cancel);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync($"grant {Catalog.PersonLogins} to \"{Logins.Server}\"", Cancel);
        }

        Assert.Equal([RolesUnchanged, PoliciesUnchanged], (await RunGuard()).Lines);
        var refused = await Assert.ThrowsAsync<MigrationException>(Migrate);

        Assert.Contains(
            $"a role in cloudsqliamuser that is not the support reader's one login: \"{Logins.Server}\", "
                + "which is a login of ours or a service account's",
            refused.Message
        );
        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            $"limit {ConnectionBudget.ServiceLogin}, support role f",
            await look.ScalarAsync<string>(
                $"select format('limit %s, support role %s', rolconnlimit, pg_has_role(oid, '{Roles.Support}', 'member')) "
                    + $"from pg_roles where rolname = '{Logins.Server}'",
                Cancel
            )
        );
    }

    [Fact]
    public async Task AReadersLoginTheGuardHasNotSeenConnectsAndReachesNothing()
    {
        await World.DeployAsync(cluster, Cancel);
        await cluster.AddReaderAsync(Cancel);

        Assert.Equal(Undressed, await Dressing(TestCluster.Reader));
        await ConnectsAndReachesNothing(TestCluster.Reader);
    }

    [Fact]
    public async Task ADressedReaderCanBeDroppedAndLeavesNothingToPutRight()
    {
        await World.DeployAsync(cluster, Cancel, reader: true);
        Assert.Equal(Dressed, await Dressing(TestCluster.Reader));
        await using (var reader = cluster.As(TestCluster.Reader))
        {
            Assert.Equal(Roles.Support, await reader.ScalarAsync<string>($"set role {Roles.Support}; select current_user::text", Cancel));
        }

        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync($"drop role \"{TestCluster.Reader}\"", Cancel);
            Assert.Equal(
                0L,
                await hand.ScalarAsync<long>(
                    $"select count(*) from pg_auth_members where roleid = '{Roles.Support}'::regrole and member <> '{TestCluster.Admin}'::regrole",
                    Cancel
                )
            );
        }

        await NothingToChange();
    }
}
