using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// The command operator-action's statements (#434 B9; slice 8, part C), sent as the sign-in
/// service's role: it takes the oldest approved action, the first operator's, starts it, ends the
/// one already started, and deletes an action's address. An operator's actions name no team, so
/// none is the other side's.
/// </summary>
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
                    one.Key,
                    world.When.AddMinutes(-1),
                    world.When
                )
            ),
            Writes(SignInSql.StartAction, new ActionStart(one.Waiting, "execution of the sample"), 1),
            Writes(SignInSql.EndAction, new ActionEnd(one.Running, "support-person: done."), 1),
            Writes(SignInSql.ClearActionAddress, new ActionKey(one.Action), 1),
        ];
    }
}
