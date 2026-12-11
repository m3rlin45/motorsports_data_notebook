namespace InfernoCloud.Data;

/// <summary>
/// Every statement a request of the web server's sends the main database (#443 K10.4), each a
/// constant with its argument record and its row record, below it. A request sends them through
/// the <see cref="TeamRequest"/> it was entered with, which gives every one its team as
/// <c>@team</c>. How a request is entered (the guard's functions) is not here: it is
/// <see cref="TeamDatabase"/>'s own.
/// <para>
/// The form, which the statement check (#443 K10.4, slice 6 of #434) reads: every statement takes
/// <c>@team</c> and binds <c>team_id = @team</c> on every team table it reads or writes, although
/// the guard's policy holds the role to the team anyway, so that the server and the database each
/// keep teams apart alone; it calls no function but an immutable built-in, <c>now</c> or
/// <c>clock_timestamp</c>; and an argument record has no property named team.
/// </para>
/// </summary>
public static class TeamSql
{
    // --- The web app's session (#434 B2) --------------------------------------------------------

    /// <summary>The team's record of a person: their name.</summary>
    public static readonly Statement<PersonAt, Named> PersonName = Statement<PersonAt, Named>.Of(
        "select p.name from team.person p where p.team_id = @team and p.id = @Person"
    );
}

/// <summary>A person of the request's team, by id.</summary>
public sealed record PersonAt(Guid Person);

/// <summary>A name.</summary>
public sealed record Named(string Name);
