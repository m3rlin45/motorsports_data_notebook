namespace InfernoCloud.Data;

/// <summary>
/// Who acted, as a team's audit log names it (#433, ruling 90): a kind and, where the kind has one,
/// an id. The data layer names the actor to the database for the transaction
/// (<see cref="Transaction.ActAsAsync"/>), and the trigger on a membership writes it into the
/// membership's audit row; an audit row a statement writes itself names its kind by the same
/// constants. The kinds are these and no others:
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b><see cref="PersonKind"/></b>: a member acting in a team, named by the acting member's
/// person in that team, since authorship in a team is by person and never by account (#434 B1): an
/// owner or an admin who removes a member, and, in the coming steps of the members page, who
/// changes a role or hands the team over.</item>
/// <item><b><see cref="UserKind"/></b>: an account's own step, named by the account: accepting an
/// invitation, a recovery, a change of its address, and its deletion when that comes.</item>
/// <item><b><see cref="OperatorKind"/></b>: the operator's commands (#434 B9), with no id: the
/// operator has no row in a team's tables.</item>
/// </list>
/// Two more are written by the database itself and never named by the data layer: the support
/// reader's entry (<c>support reader</c>), and, for a membership written by a transaction that named
/// no actor, the role that wrote it (<c>database role …</c>), so that a change made outside the
/// services never looks like a person's.
/// </remarks>
internal sealed record Actor
{
    /// <summary>A member acting in a team, by their person there.</summary>
    internal const string PersonKind = "person";

    /// <summary>An account acting for itself, by its id.</summary>
    internal const string UserKind = "user";

    /// <summary>The operator of the service, with no id.</summary>
    internal const string OperatorKind = "operator";

    /// <summary>Every kind the data layer names, in one place.</summary>
    internal static readonly IReadOnlyList<string> Kinds = [PersonKind, UserKind, OperatorKind];

    /// <summary>The operator, for its commands.</summary>
    internal static readonly Actor Operator = new(OperatorKind, null);

    private Actor(string kind, Guid? id)
    {
        Kind = kind;
        Id = id;
    }

    /// <summary>One of <see cref="Kinds"/>.</summary>
    internal string Kind { get; }

    /// <summary>The person or the account; null for the operator.</summary>
    internal Guid? Id { get; }

    /// <summary>A member acting in a team.</summary>
    /// <param name="person">The acting member's person in the team acted in.</param>
    internal static Actor Person(Guid person) => new(PersonKind, person);

    /// <summary>An account acting for itself.</summary>
    /// <param name="account">The account's id.</param>
    internal static Actor User(Guid account) => new(UserKind, account);
}
