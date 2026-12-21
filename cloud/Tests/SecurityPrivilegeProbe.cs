using InfernoCloud.Schema;

namespace InfernoCloud.Tests;

internal static class SecurityPrivilegeProbe
{
    /// <summary>
    /// In the statement checker only, temporarily withhold all critical writes from its planning
    /// role so that PostgreSQL itself proves whether a prepared statement may perform them.
    /// Call as the administrative role within a savepoint and roll it back afterward.
    /// Preserve other grants, including the restriction on updating team_id.
    /// </summary>
    internal static string RestrictOrdinaryWritesSql(string role)
    {
        static string Quoted(string text) => "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";

        var rows = string.Join(
            ",\n",
            SecurityPolicy.Mutations.Select(write =>
                $"({Quoted(write.Schema + "." + write.Table)}::regclass, {Quoted(write.Operation)}, array[{string.Join(", ", write.Columns.Select(Quoted))}]::text[])"
            )
        );
        return $$"""
            do $security$
            declare
                planned_role text := {{Quoted(role)}};
                mutation record;
                ordinary_columns text;
                protected_columns text;
            begin
                for mutation in select * from (values {{rows}}) as m(tab, operation, columns) loop
                    if mutation.operation = 'DELETE' then
                        execute format('revoke delete on table %s from %I', mutation.tab, planned_role);
                        if has_table_privilege(planned_role, mutation.tab, 'delete') then
                            raise exception 'statement check could not withhold delete on %', mutation.tab;
                        end if;
                    else
                        select string_agg(quote_ident(attname), ', ' order by attnum)
                            filter (where mutation.operation = 'INSERT' or attname = any(mutation.columns)),
                            string_agg(quote_ident(attname), ', ' order by attnum)
                            filter (where mutation.operation = 'UPDATE' and not attname = any(mutation.columns)
                                and has_column_privilege(planned_role, mutation.tab, attnum, 'update'))
                        into protected_columns, ordinary_columns
                        from pg_catalog.pg_attribute
                        where attrelid = mutation.tab and attnum > 0 and not attisdropped;
                        if protected_columns is null then
                            raise exception 'statement check found no protected columns on %', mutation.tab;
                        end if;

                        execute format('revoke %s on table %s from %I', mutation.operation, mutation.tab, planned_role);
                        execute format('revoke %s (%s) on table %s from %I',
                            mutation.operation, protected_columns, mutation.tab, planned_role);
                        if ordinary_columns is not null then
                            execute format('grant update (%s) on table %s to %I', ordinary_columns, mutation.tab, planned_role);
                        end if;

                        if exists (
                            select from pg_catalog.pg_attribute
                            where attrelid = mutation.tab and attnum > 0 and not attisdropped
                              and (mutation.operation = 'INSERT' or attname = any(mutation.columns))
                              and has_column_privilege(planned_role, mutation.tab, attnum, mutation.operation)
                        ) then
                            raise exception 'statement check could not withhold % on %', mutation.operation, mutation.tab;
                        end if;
                    end if;
                end loop;
            end
            $security$;
            """;
    }
}
