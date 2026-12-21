namespace InfernoCloud.Data;

public static class TeamSql
{

    public static readonly Statement<PersonAt, Named> PersonName = Statement<PersonAt, Named>.Read(
        "select p.name from team.person p where p.team_id = @team and p.id = @Person"
    );
}

public sealed record PersonAt(Guid Person);

public sealed record Named(string Name);
