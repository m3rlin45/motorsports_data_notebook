using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// The break-glass (#434 B9). The list's one person's account has, in each team, an ended
/// break-glass under the same ids; the team's owner is its one owner or admin.
/// </summary>
internal sealed class BreakGlassSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var a = world.A;
        return
        [
            Reads(SignInSql.TeamInRegistry, new TeamAt(a.Team), new RegisteredTeamRow(a.Name, "active")),
            Reads(SignInSql.HoldTeamInRegistry, new TeamAt(a.Team), new RegisteredTeamRow(a.Name, "active")),
            Reads(
                SignInSql.OperatorMembershipOfAccountInTeam,
                new MemberAt(a.Team, world.SupportAccount),
                new OperatorMembershipRow(world.SupportMembership, true, false)
            ),
            Reads(SignInSql.BreakGlassRecipients, new TeamAt(a.Team), new NoticeRecipientRow(a.Owner, $"owner@{a.Name}.example")),
            // The former member's person, which has no membership, for the account that is no member.
            Writes(
                SignInSql.InsertOperatorMembership,
                new NewSupportMembership(a.Team, Guid.CreateVersion7(), world.FormerPerson, a.Joiner, "Looking into a report of abuse", 24),
                Actor.Operator,
                1
            ),
            Writes(SignInSql.RecordBreakGlassOpened, new SecurityEvent(Guid.CreateVersion7(), world.SupportAccount, "let in"), 1),
            Writes(SignInSql.RecordBreakGlassTold, new SecurityEvent(Guid.CreateVersion7(), a.Owner, "told"), 1),
            Writes(
                SignInSql.EndOperatorMembership,
                new MembershipGoneOf(a.Team, world.SupportMembership, world.SupportAccount),
                Actor.Operator,
                1
            ),
        ];
    }
}
