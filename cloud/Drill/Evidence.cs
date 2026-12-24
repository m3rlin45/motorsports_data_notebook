using System.Text.Json;
using Npgsql;

public static class Evidence
{
    // Require the actual earlier state as well as the result. A clone taken after
    // the revocation cannot give a green drill by replaying nothing.
    public static async Task CheckAsync(NpgsqlDataSource database, JsonElement fixture, bool revoked, CancellationToken cancel)
    {
        await using var connection = await database.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);
        await using var check = new NpgsqlCommand("""
            set transaction read only;
            set local role migrator;
            select
                (select count(*) from team.membership m
                    join operator.team t on t.id = m.team_id
                    join account.user_account u on u.id = m.user_id
                    join account.credential c on c.user_id = u.id
                    where u.is_test and t.is_test and t.status = 'active' and m.role = 'owner'
                      and (t.id, u.id, c.id) in ((@team, @account, @retainedCredential),
                                                (@controlTeam, @controlAccount, @controlCredential))) = 2
                and exists (select from team.device where team_id = @team and id = @device
                    and (revoked_at is not null) = @revoked)
                and (select count(*) from account.credential where user_id = @account and id = @credential)
                    = case when @revoked then 0 else 1 end
                and (select count(*) from operator.security_ledger where kind = 'credential-deleted'
                    and target_id = @credential and account_id = @account)
                    = case when @revoked then 1 else 0 end
            """, connection);
        foreach (var key in new[] { "account", "team", "controlAccount", "controlTeam", "credential", "retainedCredential", "controlCredential", "device" })
            check.Parameters.AddWithValue(key, fixture.GetProperty(key).GetGuid());
        check.Parameters.AddWithValue("revoked", revoked);
        if (await check.ExecuteScalarAsync(cancel) is not true)
            throw new InvalidOperationException("Fixture state mismatch.");
    }
}
