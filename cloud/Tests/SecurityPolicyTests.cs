using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class SecurityPolicyTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EveryGrantedApplicationMutationHasOneRecoveryClassification()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var database = cluster.AsSuperuser();
        await using var connection = await database.OpenConnectionAsync(Cancel);
        var roles = Roles.All.Where(role => role != Roles.Migrator).ToArray();
        await using var command = new NpgsqlCommand(
            """
            select n.nspname::text, c.relname::text, role, operation, a.attname::text
            from pg_catalog.pg_class c
            join pg_catalog.pg_namespace n on n.oid = c.relnamespace
            join pg_catalog.pg_attribute a on a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped
            cross join unnest(@roles) as r(role)
            cross join (values ('INSERT'), ('UPDATE')) as o(operation)
            where n.nspname = any(@schemas) and c.relkind in ('r', 'p')
                and has_column_privilege(role, c.oid, a.attnum, operation)
            union all
            select n.nspname::text, c.relname::text, role, 'DELETE', null
            from pg_catalog.pg_class c
            join pg_catalog.pg_namespace n on n.oid = c.relnamespace
            cross join unnest(@roles) as r(role)
            where n.nspname = any(@schemas) and c.relkind in ('r', 'p')
                and has_table_privilege(role, c.oid, 'delete')
            order by 1, 2, 3, 4, 5
            """,
            connection
        );
        command.Parameters.AddWithValue("roles", roles);
        command.Parameters.AddWithValue("schemas", Roles.Schemas.Select(schema => schema.Schema).ToArray());
        await using var reader = await command.ExecuteReaderAsync(Cancel);
        var findings = new List<string>();
        while (await reader.ReadAsync(Cancel))
        {
            var (schema, table, role, operation, column) = (
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4)
            );
            var matched = SecurityPolicy.Writes.Where(write =>
                write.Schema == schema && write.Table == table && write.Operation == operation
                && (column is null ? write.Columns.Length == 0 : write.Columns.Contains(column, StringComparer.Ordinal))
            ).ToArray();
            var description = $"{role} may {operation} {schema}.{table}{(column is null ? "" : "." + column)}";
            if (matched.Length != 1)
                findings.Add($"{description}, which has {matched.Length} recovery classifications.");
            else if (matched[0].EventKind is not null && role != Roles.SignIn)
                findings.Add($"{description}, which requires independent protection but the writer is {Roles.SignIn} alone.");
        }
        Assert.Empty(findings);
    }

    [Fact]
    public async Task CriticalPrivilegeProbeLeavesOrdinaryWritesAndPriorRestrictionsIntact()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var database = cluster.AsSuperuser();
        await using var connection = await database.OpenConnectionAsync(Cancel);
        await using var transaction = await connection.BeginTransactionAsync(Cancel);

        async Task Execute(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            await command.ExecuteNonQueryAsync(Cancel);
        }

        async Task<bool> Allows(string expression)
        {
            await using var command = new NpgsqlCommand("select " + expression, connection, transaction);
            return (bool)(await command.ExecuteScalarAsync(Cancel))!;
        }

        // The statement check already withholds team_id. Keep that restriction in place
        // when temporarily removing critical writes.
        await Execute($"""
            revoke update on team.membership from {Roles.Migrator};
            grant update (role, guardian_consent_at) on team.membership to {Roles.Migrator};
            revoke insert on account.credential from {Roles.Migrator};
            grant insert (id) on account.credential to {Roles.Migrator};
            """);

        await transaction.SaveAsync("ordinary", Cancel);
        await Execute(SecurityPrivilegeProbe.RestrictOrdinaryWritesSql(Roles.Migrator));
        Assert.False(await Allows($"has_column_privilege('{Roles.Migrator}', 'team.membership', 'role', 'update')"));
        Assert.False(await Allows($"has_column_privilege('{Roles.Migrator}', 'team.membership', 'team_id', 'update')"));
        Assert.True(await Allows($"has_column_privilege('{Roles.Migrator}', 'team.membership', 'guardian_consent_at', 'update')"));
        Assert.True(await Allows($"has_column_privilege('{Roles.Migrator}', 'account.credential', 'sign_count', 'update')"));
        Assert.False(await Allows($"has_column_privilege('{Roles.Migrator}', 'account.credential', 'id', 'insert')"));
        Assert.False(await Allows($"has_table_privilege('{Roles.Migrator}', 'team.membership', 'delete')"));
        await transaction.RollbackAsync("ordinary", Cancel);
        Assert.True(await Allows($"has_column_privilege('{Roles.Migrator}', 'team.membership', 'role', 'update')"));
        Assert.True(await Allows($"has_column_privilege('{Roles.Migrator}', 'account.credential', 'id', 'insert')"));
    }
}
