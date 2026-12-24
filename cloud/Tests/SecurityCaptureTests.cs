using InfernoCloud.Schema;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class SecurityCaptureTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheInstalledTriggersCaptureEveryDeclaredEventAndIgnoreOrdinaryAndUnchangedWrites()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var member = await World.AddMemberAsync(cluster, team, "Driver", "driver", Cancel);
        var (action, support, invitation, operation) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await World.AsAsync(
            cluster,
            TestCluster.Logins.Master,
            Roles.Master,
            async connection =>
            {
                await connection.RunAsync(
                    """
                    insert into operator.operator_action (id, operator_id, session_id, kind, name, state, confirmation_hash)
                    values (@id, uuidv7(), uuidv7(), 'make team', 'Another team', '', @hash)
                    """,
                    Cancel, ("id", action), ("hash", World.MadeUp())
                );
                await connection.RunAsync("update operator.operator_action set iap_approved_at = now() where id = @id", Cancel, ("id", action));
            },
            Cancel
        );

        await World.AsSignInAsync(
            cluster,
            async connection =>
            {
                await connection.RunAsync("select set_config('recovery.transaction_id', @operation, true)", Cancel, ("operation", operation.ToString("D")));
                await connection.RunAsync(
                    """
                    update account.credential set label = 'My passkey' where user_id = @owner;
                    update account.user_account set email = email where id = @member;
                    update team.membership set role = role where team_id = @team and id = @membership;
                    update operator.operator_action set execution = 'rehearsal', started_at = now() where id = @action;
                    """,
                    Cancel,
                    ("owner", team.User), ("member", member.User), ("team", team.Team), ("membership", member.Membership), ("action", action)
                );
                Assert.Equal(0, await connection.ScalarAsync<long>("select count(*) from operator.security_ledger where transaction_id = @operation", Cancel, ("operation", operation)));

                await connection.RunAsync(
                    """
                    update account.user_account set email_verified_at = now() where id = @member;
                    delete from account.credential where user_id = @owner;
                    update team.membership set role = 'viewer' where team_id = @team and id = @membership;
                    insert into operator.support_person (id, user_id, name) values (@support, @member, 'Support');
                    update operator.support_person set removed_at = now() where id = @support;
                    delete from team.membership where team_id = @team and id = @membership;
                    delete from account.user_account where id = @member;
                    insert into team.invitation (team_id, id, email, role, token_hash, expires_at, invited_by)
                        values (@team, @invitation, 'invited@example.com', 'viewer', @hash, now() + interval '1 day', @person);
                    update team.invitation set revoked_at = now() where team_id = @team and id = @invitation;
                    update operator.team set status = 'deleted', deleted_at = now(),
                        purge_after = (now() at time zone 'UTC' + interval '14 days') at time zone 'UTC', deleted_by = @owner where id = @team;
                    update operator.operator_action set ended_at = now(), outcome = 'Done' where id = @action;
                    """,
                    Cancel,
                    ("owner", team.User), ("member", member.User), ("team", team.Team), ("membership", member.Membership),
                    ("support", support), ("invitation", invitation), ("hash", World.MadeUp()), ("person", team.Person), ("action", action)
                );
                Assert.Equal(7, await connection.ScalarAsync<long>("select count(*) from operator.security_ledger where transaction_id = @operation", Cancel, ("operation", operation)));
            },
            Cancel
        );

        await using var database = cluster.AsSuperuser();
        var kinds = await database.ScalarAsync<string[]>(
            "select array_agg(distinct kind order by kind) from operator.security_ledger",
            Cancel
        );
        Assert.Equal(SecurityPolicy.CriticalEventKinds.Order(StringComparer.Ordinal), kinds.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task TheLedgerGroupsUnconfiguredTransactionsAndRollsBackWithTheirWrites()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var member = await World.AddMemberAsync(cluster, team, "Driver", "driver", Cancel);

        Task ChangeMember(string role) => World.AsSignInAsync(cluster, async connection =>
        {
            await connection.RunAsync(
                "update team.membership set role = @role where team_id = @team and id = @membership",
                Cancel, ("role", role), ("team", team.Team), ("membership", member.Membership)
            );
            await connection.RunAsync(
                "update account.user_account set email_verified_at = clock_timestamp() where id = @member",
                Cancel, ("member", member.User)
            );
        }, Cancel);

        await ChangeMember("viewer");
        await ChangeMember("driver");

        await using var database = cluster.AsSuperuser();
        var operations = await database.ScalarAsync<long[]>(
            "select array(select count(*) from operator.security_ledger group by transaction_id order by count(*))",
            Cancel
        );
        Assert.Equal([2L, 2L], operations);
        Assert.Equal(0, await database.ScalarAsync<long>("select count(*) from operator.security_ledger where protected_at is not null", Cancel));

        await Assert.ThrowsAsync<InvalidOperationException>(() => World.AsSignInAsync(cluster, async connection =>
        {
            await connection.RunAsync(
                "update team.membership set role = 'viewer' where team_id = @team and id = @membership",
                Cancel, ("team", team.Team), ("membership", member.Membership)
            );
            throw new InvalidOperationException("refused");
        }, Cancel));
        Assert.Equal(4, await database.ScalarAsync<long>("select count(*) from operator.security_ledger", Cancel));
        Assert.Equal("driver", await database.ScalarAsync<string>(
            "select role from team.membership where team_id = @team and id = @membership",
            Cancel, ("team", team.Team), ("membership", member.Membership)
        ));
    }
}
