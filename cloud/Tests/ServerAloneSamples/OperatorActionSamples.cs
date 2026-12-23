using InfernoCloud.Data;

namespace InfernoCloud.Tests;

internal sealed class OperatorActionSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var one = world.OperatorOne;
        return
        [
            Reads(
                SignInSql.TakeAction,
                None.Value,
                new ActionWaiting(
                    one.Waiting,
                    "support person remove",
                    null,
                    null,
                    world.SupportPerson,
                    null,
                    null,
                    null,
                    null,
                    true,
                    true,
                    one.Account,
                    one.Session,
                    null,
                    true,
                    world.When.AddMinutes(-1),
                    world.When,
                    false
                )
            ),
            Writes(SignInSql.StartAction, new ActionStart(one.Waiting, "execution of the sample"), 1),
            Writes(SignInSql.EndAction, new ActionEnd(one.Running, "support-person: done."), 1),
            Writes(SignInSql.ClearActionAddress, new ActionKey(one.Action), 1),
        ];
    }
}
