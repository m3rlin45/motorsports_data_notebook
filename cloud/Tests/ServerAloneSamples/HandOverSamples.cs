using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// The team handed over on the members page (#434 B4; #433, rulings 92 and 94; slice 6): the
/// owner's membership of team A made an admin's and the first account's, a driver's, made the
/// owner's, and the security event.
/// </summary>
internal sealed class HandOverSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var a = world.A;
        var demote = new OwnerChange(a.Team, world.OwnerMembership, a.Owner);
        var promote = new HeirOfAge(a.Team, world.FirstMembership, world.First, Ages.BornBy(Today, Ages.Owner));
        return
        [
            new HandOverSample(SignInSql.DemoteOwner, demote, promote, Actor.Person(world.OwnerPerson)),
            new HandOverSample(SignInSql.PromoteToOwner, demote, promote, Actor.Person(world.OwnerPerson)),
            Writes(SignInSql.RecordHandOver, new SecurityEvent(Guid.CreateVersion7(), a.Owner, "{}"), 1),
        ];
    }

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    /// <summary>
    /// One of a hand-over's two writes, sent as the step sends both, in one transaction of the
    /// sign-in service's that names the owner's person first: the owner's membership made an
    /// admin's, then the member's (of age, as the world plants the first account) made the
    /// owner's. Neither commits alone: a team keeps one owner at once (the unique index) and at
    /// commit (the deferred trigger). Its one run answers the rows its own statement wrote, one.
    /// </summary>
    private sealed class HandOverSample(object sampled, OwnerChange demote, HeirOfAge promote, Actor actor) : Sample
    {
        public override object Statement => sampled;

        public override int Runs => 1;

        public override Answered Expected(int run) => Answered.OfWritten(1);

        public override async Task<Answered> SendAsync(Senders senders, Sender sender, int run) =>
            sender == Sender.SignIn
                ? Answered.OfWritten(
                    await senders.AsSignInAsync(async transaction =>
                    {
                        await transaction.ActAsAsync(actor);
                        var demoted = await transaction.RunAsync(SignInSql.DemoteOwner, demote);
                        var promoted = await transaction.RunAsync(SignInSql.PromoteToOwner, promote);
                        return ReferenceEquals(sampled, SignInSql.DemoteOwner) ? demoted : promoted;
                    })
                )
                : throw new InvalidOperationException("a membership is written by the sign-in service alone");
    }
}
