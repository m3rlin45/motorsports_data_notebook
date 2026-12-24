using System.Text;

namespace InfernoCloud.Schema;

/// <summary>The ledger trigger and its function are generated from the critical mutation
/// declarations checked against the database grants. Every captured row carries the IDs and categories
/// defined in the same declaration, grouped into its PostgreSQL transaction.</summary>
internal static class SecurityCapture
{
    internal static string Body => $$"""

        declare
            change_kind text;
            account_id uuid;
            team_id uuid;
            target_id uuid;
            new_role text;
            prior_role text;
            change_state text;
            operation_id uuid;
        begin
            if current_user <> '{{Roles.SignIn}}' then
                return null;
            end if;
            case tg_table_schema || '.' || tg_table_name
        {{Cases()}}
            end case;
            if change_kind is not null then
                operation_id := nullif(current_setting('recovery.transaction_id', true), '')::uuid;
                if operation_id is null then
                    operation_id := uuidv7();
                    perform set_config('recovery.transaction_id', operation_id::text, true);
                end if;
                insert into operator.security_ledger (transaction_id, kind, account_id, team_id, target_id, role, prior_role, state)
                values (operation_id, change_kind, account_id, team_id, target_id, new_role, prior_role, change_state);
            end if;
            return null;
        end

        """;

    private static string Cases()
    {
        var text = new StringBuilder();
        foreach (var table in SecurityPolicy.Mutations.GroupBy(mutation => (mutation.Schema, mutation.Table)))
        {
            text.AppendLine($"        when '{table.Key.Schema}.{table.Key.Table}' then");
            text.AppendLine("            case tg_op");
            foreach (var operation in table.GroupBy(mutation => mutation.Operation))
            {
                if (operation.Count() != 1)
                    throw new InvalidOperationException($"More than one recovery event for {table.Key.Schema}.{table.Key.Table} {operation.Key}.");
                var mutation = operation.Single();
                text.AppendLine($"                when '{mutation.Operation}' then");
                var condition = mutation.Condition;
                if (mutation.Operation == "UPDATE")
                {
                    var changed = string.Join(" or ", mutation.Columns.Select(column => $"old.{column} is distinct from new.{column}"));
                    condition = condition is null ? changed : $"({changed}) and ({condition})";
                }
                if (condition is not null)
                    text.AppendLine($"                    if {condition} then");

                var prefix = condition is null ? "                    " : "                        ";
                text.AppendLine($"{prefix}change_kind := '{mutation.EventKind}';");

                var fields = mutation.Fields!;
                foreach (var (variable, expression) in new[]
                {
                    ("account_id", fields.AccountId), ("team_id", fields.TeamId), ("target_id", fields.TargetId),
                    ("new_role", fields.Role), ("prior_role", fields.PriorRole), ("change_state", fields.State)
                })
                {
                    if (expression is not null)
                        text.AppendLine($"{prefix}{variable} := {expression};");
                }
                if (condition is not null)
                    text.AppendLine("                    end if;");
            }
            text.AppendLine("            end case;");
        }
        return text.ToString().ReplaceLineEndings("\n").TrimEnd();
    }

    internal static IEnumerable<Trigger> Triggers() =>
        SecurityPolicy.Mutations.GroupBy(mutation => (mutation.Schema, mutation.Table)).Select(table =>
        {
            var events = table.Select(mutation => mutation.Operation).ToHashSet(StringComparer.Ordinal);
            var declared = string.Join(" or ", new[] { "INSERT", "UPDATE", "DELETE" }.Where(events.Contains).Select(operation => operation.ToLowerInvariant()));
            // pg_get_triggerdef prints events in this order.
            var printed = string.Join(" OR ", new[] { "INSERT", "DELETE", "UPDATE" }.Where(events.Contains));
            var (schema, name) = table.Key;
            return new Trigger(
                schema, name, "security_ledger_change",
                $"create trigger security_ledger_change after {declared} on {schema}.{name} for each row execute function operator.capture_security_change()",
                $"CREATE TRIGGER security_ledger_change AFTER {printed} ON {schema}.{name} FOR EACH ROW EXECUTE FUNCTION operator.capture_security_change()",
                RequiresTable: "operator.security_ledger"
            );
        });
}
