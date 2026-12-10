namespace InfernoCloud.Schema;

/// <summary>
/// The policy script (#443 K10.2): every grant and every policy, in one place. A migration file
/// never writes one, so a new table gets all of it with no line written by hand.
/// </summary>
/// <remarks>
/// <para>
/// It runs inside the <c>migrate</c> step's transaction, before the files and again after them
/// (<see cref="Migrator"/>), as the role that owns each thing, and changes only what differs.
/// The <c>guard</c> step runs it too when the database has recorded this very script: what it
/// finds to change then was changed by hand (<see cref="Guard"/>).
/// </para>
/// <para>
/// It gives; it does not take away. A grant that is on no list is the catalog test's to find
/// (<see cref="Catalog"/>), and fails the deploy: it is never revoked silently.
/// </para>
/// <para>
/// So far: who may use each schema. The team tables' policies, their grants and the guard's
/// functions come with the first tables.
/// </para>
/// </remarks>
public static class Policies
{
    /// <summary>
    /// Who may use each schema: the exact list. Using a schema lets a role name the things in it
    /// and gives it none of them.
    /// </summary>
    /// <remarks>
    /// The web server's role is given nothing on <c>account</c> or <c>operator</c> (#434 B4): it
    /// reaches a sign-in only through the guard's functions, which run as their owner.
    /// </remarks>
    public static readonly (string Schema, string Role)[] SchemaUse =
    [
        (Roles.TeamSchema, Roles.Team),
        (Roles.TeamSchema, Roles.SignIn),
        (Roles.TeamSchema, Roles.GuardOwner),
        (Roles.AccountSchema, Roles.SignIn),
        (Roles.AccountSchema, Roles.GuardOwner),
        (Roles.OperatorSchema, Roles.SignIn),
        (Roles.OperatorSchema, Roles.GuardOwner),
        (Roles.GuardSchema, Roles.Team),
    ];

    /// <summary>The rules, in the order they are put right.</summary>
    public static IReadOnlyList<Rule> Script() =>
        [
            .. Roles.Owners.Select(owner =>
            {
                var use = SchemaUse
                    .Where(use => Roles.Schemas.Single(schema => schema.Schema == use.Schema).Owner == owner)
                    .ToArray();
                return new Rule(
                    $"each role that works in a schema of {owner}'s may use it",
                    """
                    select format('grant usage on schema %I to %I', want.schema, want.role)
                    from unnest(@schemas, @roles) with ordinality as want (schema, role, position)
                    join pg_namespace n on n.nspname = want.schema
                    join pg_roles r on r.rolname = want.role
                    where not exists (
                        select from aclexplode(coalesce(n.nspacl, acldefault('n', n.nspowner))) a
                        where a.grantee = r.oid and a.privilege_type = 'USAGE'
                    )
                    order by want.position
                    """,
                    ("schemas", use.Select(pair => pair.Schema).ToArray()),
                    ("roles", use.Select(pair => pair.Role).ToArray())
                )
                {
                    As = owner,
                };
            }),
        ];

    /// <summary>What tells one version of the script from another (<see cref="Schema.Script.Hash"/>).</summary>
    public static string Hash(IReadOnlyList<Rule> script) => Schema.Script.Hash(script);
}
