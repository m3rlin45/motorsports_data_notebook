using InfernoCloud.Data;
using InfernoCloud.Schema;
using InfernoCloud.SignIn;
using Npgsql;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class TestTeamTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private async Task<(TeamOf Alpha, TeamOf Tango)> BothAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        return (await World.MakeTeamAsync(cluster, "alpha", Cancel), await World.MakeTeamAsync(cluster, "tango", Cancel, isTest: true));
    }

    [Fact]
    public void TheMigrationsDomainIsTheCodes() =>
        Assert.Contains($"email like '%@{TestAddresses.Domain}'", MigrationFile.Shipped().Single(file => file.Name == "test_team").Text, StringComparison.Ordinal);

    // Written by the superuser, whom no right holds back.
    [Fact]
    public async Task TheDatabaseKeepsTestUsersAndTestTeamsToEachOtherAndAsTheyWereMade()
    {
        var (alpha, tango) = await BothAsync();
        await using var hand = cluster.AsSuperuser();
        Assert.Equal(
            "alpha f f, tango t t",
            await hand.ScalarAsync<string>(
                """
                select string_agg(format('%s %s %s', t.name, t.is_test, a.is_test), ', ' order by t.name)
                from operator.team t join team.membership m on m.team_id = t.id join account.user_account a on a.id = m.user_id
                """,
                Cancel
            )
        );

        const string Join = "insert into team.membership (team_id, person_id, user_id, role) values (@team, uuidv7(), @other, 'viewer')";
        foreach (var (team, other, across) in new[] { (alpha, tango, "ada@inferno.invalid"), (tango, alpha, "ada@example.com") })
        {
            foreach (
                var (sql, refused) in new[]
                {
                    ("update operator.team set is_test = not is_test where id = @team", "whether a team is a test team never changes"),
                    ("update account.user_account set is_test = not is_test where id = @user", "whether an account is a test user's never changes"),
                    ("update account.user_account set email = @across where id = @user", "user_account_test_address"),
                    (Join, "a test user joins a test team alone"),
                    (Join.Replace("@other", "uuidv7()", StringComparison.Ordinal), "a test user joins a test team alone"),
                    ("update team.membership set user_id = @other where team_id = @team", "a test user joins a test team alone"),
                    ("update team.membership set team_id = @team where user_id = @other", "a test user joins a test team alone"),
                }
            )
            {
                var thrown = await Assert.ThrowsAsync<PostgresException>(() =>
                    hand.RunAsync(sql, Cancel, ("team", team.Team), ("user", team.User), ("other", other.User), ("across", across))
                );
                Assert.Contains(refused, thrown.MessageText, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task TheServiceRefusesWhatWouldCrossTheLine()
    {
        var (alpha, tango) = await BothAsync();
        var real = (await SupportGrantTests.ListedAsync(cluster, "Sam", Cancel)).Id;
        var test = Guid.CreateVersion7();
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync("insert into operator.support_person (id, user_id, name) values (@id, @user, 'Tess')", Cancel, ("id", test), ("user", tango.User));
        }

        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var signIn = new SignInDatabase(database);
        var now = DateTimeOffset.UtcNow;
        foreach (var (team, support, across, within) in new[] { (alpha, test, "val@inferno.invalid", "val@example.com"), (tango, real, "val@example.com", "val@inferno.invalid") })
        {
            var account = await World.AccountPassAsync(cluster, team.User, team.Credential, Cancel);
            Assert.IsType<AddressAsking.Unavailable>((await World.AskAddressChangeAsync(cluster, account, across, Cancel)).Asking);

            var pass = await SupportGrantTests.PassAsync(cluster, team.User, team.Team, Cancel);
            Task<SignInStep<Inviting>> InviteAsync(string address) =>
                signIn.InviteMemberAsync(
                    Permissions.MembersInvite, new MemberToInvite(pass, "viewer", address, "Val", null, World.MadeUp(), now.AddDays(7), Asks.DayOf(now), now - Invitations.Window, 100, 100, 100),
                    _ => Task.CompletedTask,
                    Cancel
                );
            Assert.IsType<SignInStep<Inviting>.Refused>(await InviteAsync(across));
            Assert.IsType<Inviting.Made>(Assert.IsType<SignInStep<Inviting>.Done>(await InviteAsync(within)).Made);

            const string Apart = "a test user enters a test team alone, and nobody else enters one";
            Assert.Equal(Apart, Assert.IsType<SignInStep<SupportGranted>.Refused>(await SupportGrantTests.GrantAsync(cluster, pass, support, Cancel)).Why);
            var opening = await signIn.OpenBreakGlassAsync(team.Team, support, "A report of abuse", 1, Asks.DayOf(now), 100, _ => Task.CompletedTask, Cancel);
            Assert.Equal(Apart, Assert.IsType<SignInStep<BreakGlassOpened>.Refused>(opening).Why);
        }
    }
}
