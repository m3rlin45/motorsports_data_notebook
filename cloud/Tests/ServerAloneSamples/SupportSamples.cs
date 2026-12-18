using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// Support let in by a team, and the support list (#434 B9). The list's one person's account has
/// a support membership in each team, ended, under the same ids.
/// </summary>
internal sealed class SupportSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var a = world.A;
        var listed = new SupportPersonOfRow(world.SupportAccount, "Support of the list");
        var ended = new MembershipGoneOf(a.Team, world.SupportMembership, world.SupportAccount);
        return
        [
            Reads(SignInSql.SupportPeople, None.Value, new SupportPersonRow(world.SupportPerson, "Support of the list")),
            Reads(SignInSql.SupportPerson, new SupportPersonId(world.SupportPerson), listed),
            Reads(SignInSql.HoldSupportPerson, new SupportPersonOf(world.SupportPerson, world.SupportAccount), listed),
            Reads(
                SignInSql.MembershipOfAccountInTeam,
                new MemberAt(a.Team, world.SupportAccount),
                new AccountMembershipRow(world.SupportMembership, true)
            ),
            Reads(SignInSql.SupportTeamPerson, new SupportPersonAt(a.Team, world.SupportPerson), new TeamPersonRow(world.SupportTeamPerson)),
            Writes(
                SignInSql.MakeSupportTeamPerson,
                new NewSupportTeamPerson(a.Team, Guid.CreateVersion7(), "Inferno Racing support (Support of the list)", world.SupportPerson),
                1
            ),
            Writes(SignInSql.DeleteEndedSupportMembership, ended, Actor.Person(world.OwnerPerson), 1),
            // The former member's person, which has no membership, for the account that is no member.
            Writes(
                SignInSql.InsertSupportMembership,
                new NewSupportMembership(a.Team, Guid.CreateVersion7(), world.FormerPerson, a.Joiner, "Looking at alpha's lap times", 24),
                Actor.Person(world.OwnerPerson),
                1
            ),
            Reads(SignInSql.MembershipEnds, new MembershipOf(a.Team, world.SupportMembership), new EndsRow(world.When.AddDays(-1))),
            Writes(SignInSql.RecordSupportGranted, new SecurityEvent(Guid.CreateVersion7(), world.SupportAccount, "let in"), 1),
            Reads(SignInSql.OnSupportList, new AccountId(world.SupportAccount), new Taken(true)),
            Writes(SignInSql.AddSupportPerson, new NewSupportPerson(Guid.CreateVersion7(), a.Owner, "Owner of alpha"), 1),
            Reads(SignInSql.HoldSupportPersonWhole, new SupportPersonId(world.SupportPerson), listed),
            Writes(SignInSql.RemoveSupportPerson, new SupportPersonId(world.SupportPerson), 1),
            Reads(SignInSql.SupportList, None.Value, new SupportListRow(world.SupportPerson, "Support of the list", world.When, null, true)),
            Writes(SignInSql.EndSupportMembership, ended, Actor.Operator, 1),
            Writes(SignInSql.RecordSupportEnded, new SecurityEvent(Guid.CreateVersion7(), world.SupportAccount, "from the team alpha"), 1),
            // Both teams' support memberships of the account, and nothing of the second account's.
            Reads(
                SignInAcrossTeamsSql.SupportMembershipsOfAccount,
                new AccountId(world.SupportAccount),
                new SupportMembershipOfAccount(a.Team, world.SupportMembership, "alpha", false),
                new SupportMembershipOfAccount(world.B.Team, world.SupportMembership, "bravo", false)
            ),
        ];
    }
}
