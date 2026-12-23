using InfernoCloud.Data;

namespace InfernoCloud.Tests;

// The master tool's statements, sent as its role for the first operator: each must
// touch that operator's rows alone, the second operator's being the other side (`TwoTeams.OtherOf`). The registry
// of teams is every team's, by design: the master tool is the operator's, and no team's.
internal sealed class MasterSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var one = world.OperatorOne;
        var account = new OperatorId(one.Account);
        var now = DateTime.UtcNow;
        return
        [
            Reads(MasterSql.HoldIapAccount, new IapSubject(one.Subject), new OperatorRow(one.Account)),
            Writes(MasterSql.MakeIapAccount, new NewIapOperator(Guid.CreateVersion7(), "Operator three", "accounts.google.com:10003"), 1),
            Writes(MasterSql.MakeSession, new NewSession(Guid.CreateVersion7(), one.Account, World.MadeUp(), now, now + MasterDatabase.SessionLifetime), 1),
            Reads(MasterSql.IapSessionOf, new IapSession(one.Subject, one.SessionHash), new SessionRow(one.Session, one.Account, one.Name)),
            Writes(MasterSql.EndIapSession, new IapSession(one.Subject, one.SessionHash), 1),
            Reads(MasterSql.Teams, None.Value, new RegisteredTeam(world.A.Team, "alpha", "active", false), new RegisteredTeam(world.B.Team, "bravo", "active", false)),
            Reads(MasterSql.NameOnList, new SupportPersonOnList(world.SupportPerson), new ListedName("Support of the list")),
            Reads(MasterSql.SupportList, None.Value, new ListedPerson(world.SupportPerson, "Support of the list")),
            Reads(MasterSql.TeamOnRegistry, new TeamAt(world.A.Team), new ListedName("alpha")),
            Reads(MasterSql.NewestHeldLink, new HeldMailOf(one.HeldAddress, HeldMail.Recovery), new HeldLink(one.HeldLink)),
            Writes(
                MasterSql.AskAction,
                new NewAction(Guid.CreateVersion7(), one.Account, one.Session, "make team", null, null, "Team three", null, null, World.MadeUp(), true),
                1
            ),
            Writes(MasterSql.AskAddress, new NewActionAddress(one.Waiting, "owner@three.example", "Owner of three"), 1),
            Reads(
                MasterSql.HoldActionToApprove,
                new ActionToApprove(one.Action, one.Account, one.Session, one.ConfirmationHash),
                new ActionHeld("make team", one.TeamName, null, one.Address, "Owner of the team", null, null, null, null, null, true)
            ),
            Writes(MasterSql.ApproveAction, new ActionToApprove(one.Action, one.Account, one.Session, one.ConfirmationHash), 1),
            Reads(
                MasterSql.Actions,
                account,
                new ActionRow(one.Action, "make team", one.Name, one.TeamName, null, null, null, null, world.Later.AddMinutes(-5), true, null, null, null, null, null, true),
                new ActionRow(
                    one.Waiting,
                    "support person remove",
                    one.Name,
                    null,
                    null,
                    "Support of the list",
                    null,
                    null,
                    world.When.AddMinutes(-1),
                    false,
                    world.When,
                    null,
                    null,
                    null,
                    null,
                    false
                ),
                new ActionRow(
                    one.Running,
                    "support person add",
                    one.Name,
                    $"Support of {one.Name}",
                    null,
                    null,
                    null,
                    null,
                    world.When.AddMinutes(-3),
                    false,
                    world.When.AddMinutes(-2),
                    world.When.AddMinutes(-1),
                    null,
                    null,
                    null,
                    false
                )
            ),
        ];
    }
}
