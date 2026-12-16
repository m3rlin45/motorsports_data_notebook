using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// make-team's statements (#434 B9).
/// </summary>
internal sealed class MakeTeamSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var a = world.A;
        var later = new DateTimeOffset(world.Later);
        return
        [
            Reads(SignInSql.AccountOfAddress, new Address(a.OwnerAddress), new Taken(true)),
            // A team of its own, beside A and B.
            Writes(SignInSql.MakeRegistryRow, new RegistryRow(Guid.CreateVersion7(), "charlie"), 1),
            Writes(SignInSql.MakeAnchor, new Anchor(Guid.CreateVersion7()), 1),
            Writes(SignInSql.MakePerson, new NewPerson(a.Team, Guid.CreateVersion7(), "New in alpha"), 1),
            Writes(
                SignInSql.InviteOwner,
                new NewInvitation(a.Team, Guid.CreateVersion7(), "new-owner@alpha.example", world.OwnerPerson, World.MadeUp(), later),
                1
            ),
            Writes(SignInSql.AuditOperator, new OperatorAudit(a.Team, Guid.CreateVersion7(), "team made", a.Team, "team", "made again"), 1),
        ];
    }
}
