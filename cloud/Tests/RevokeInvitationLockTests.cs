using System.Security.Cryptography;
using InfernoCloud.Data;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class RevokeInvitationLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    private async Task<(TeamOf Team, InvitationKey Key, Guid Invitation, Guid Ceremony, Guid Account, byte[] Pass)> SetUpAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var (invitation, person, token, pass) = (Guid.CreateVersion7(), Guid.CreateVersion7(), World.MadeUp(), World.MadeUp());
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                """
                insert into team.person (team_id, id, name) values (@team, @person, 'Dan Driver');
                insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
                values (@team, @invitation, 'dan@example.com', 'driver', @person, @by, @token, now() + interval '7 days');
                insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@owner, @team, @pass, now() + interval '5 minutes');
                """,
                Cancel,
                ("team", team.Team),
                ("person", person),
                ("invitation", invitation),
                ("by", team.Person),
                ("token", token),
                ("owner", team.User),
                ("pass", pass)
            );
        }

        var key = new InvitationKey(team.Team, token);
        Guid account = default;
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var opened = Assert.IsType<InvitationOpening.Opened>(
            await new SignInDatabase(database).OpenInvitationAsync(
                key,
                DateTimeOffset.UtcNow.AddMinutes(5),
                (registrant, _) =>
                {
                    account = registrant.Account;
                    return Task.FromResult(new RegistrationCeremony("{}", registrant.Account.ToString("D")));
                },
                World.NoSignIn,
                Cancel
            )
        );
        return (team, key, invitation, opened.Ceremony, account, pass);
    }

    private async Task<InvitationAcceptance> AcceptAsync(InvitationKey key, Guid ceremony)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).AcceptInvitationAsync(
            key,
            ceremony,
            World.Adult,
            World.Today,
            (state, _) =>
                Task.FromResult<VerifiedPasskey?>(
                    new VerifiedPasskey(Guid.Parse(state), RandomNumberGenerator.GetBytes(16), RandomNumberGenerator.GetBytes(77), 0, true, ["internal"])
                ),
            World.NoAssertion,
            new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
            Cancel
        );
    }

    private async Task<SignInStep<Guid>> RevokeAsync(byte[] pass, Guid invitation)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).RevokeInvitationAsync(Permissions.InvitationRevoke, pass, invitation, Cancel);
    }

    private Task<string> StateAsync(Guid invitation, Guid account, Guid ceremony) =>
        Look<string>(
            """
            select concat_ws(', ',
                (select concat_ws(' ', coalesce(email, 'no address'), case when accepted_at is not null then 'accepted' end,
                    case when revoked_at is not null then 'revoked' end) from team.invitation where id = @invitation),
                (select count(*) || ' audited' from team.audit_outbox where action = 'invitation revoked' and target_id = @invitation),
                (select count(*) || ' account' from account.user_account where id = @account),
                (select count(*) || ' membership' from team.membership where user_id = @account),
                (select case when used_at is not null then 'ceremony used' else 'ceremony unused' end from account.webauthn_ceremony where id = @ceremony))
            """,
            ("invitation", invitation),
            ("account", account),
            ("ceremony", ceremony)
        );

    [Fact]
    public async Task ARevocationFirstRefusesTheAcceptanceThatWaitedForIt()
    {
        var (team, key, invitation, ceremony, account, pass) = await SetUpAsync();
        Task<SignInStep<Guid>> revoking;
        Task<InvitationAcceptance> accepting;
        await using (var held = await RecoveryLockTests.Held.BeginAsync(cluster, "select from team.team where team_id = @team for update", ("team", team.Team)))
        {
            revoking = RevokeAsync(pass, invitation);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            accepting = AcceptAsync(key, ceremony);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
            Assert.False(revoking.IsCompleted || accepting.IsCompleted);
        }

        Assert.Equal(invitation, Assert.IsType<SignInStep<Guid>.Done>(await revoking.WaitAsync(Ends, Cancel)).Made);
        Assert.IsType<InvitationAcceptance.Refused>(await accepting.WaitAsync(Ends, Cancel));
        Assert.Equal("dan@example.com revoked, 1 audited, 0 account, 0 membership, ceremony used", await StateAsync(invitation, account, ceremony));
    }

    [Fact]
    public async Task AnAcceptanceFirstRefusesTheRevocationThatWaitedForIt()
    {
        var (_, key, invitation, ceremony, account, pass) = await SetUpAsync();
        Task<SignInStep<Guid>> revoking;
        Task<InvitationAcceptance> accepting;
        await using (
            var held = await RecoveryLockTests.Held.BeginAsync(
                cluster,
                "insert into account.user_account (id, email) values (@id, 'holding@example.com')",
                ("id", account)
            )
        )
        {
            accepting = AcceptAsync(key, ceremony);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            revoking = RevokeAsync(pass, invitation);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
            Assert.False(revoking.IsCompleted || accepting.IsCompleted);
        }

        Assert.IsType<InvitationAcceptance.Accepted>(await accepting.WaitAsync(Ends, Cancel));
        var refused = Assert.IsType<SignInStep<Guid>.Refused>(await revoking.WaitAsync(Ends, Cancel));
        Assert.Equal("the invitation was accepted or revoked while the step waited for its row", refused.Why);
        Assert.Equal("no address accepted, 0 audited, 1 account, 1 membership, ceremony used", await StateAsync(invitation, account, ceremony));
    }
}
