using InfernoCloud.Data;

namespace InfernoCloud.Tests;

// One statement's sample for the server-alone proof (`ServerAlone`): its arguments, and what it must answer or
// write, on the world `TwoTeams` plants. Most have one run; a statement that answers whether something exists has
// a second, which only the other side's rows would answer yes to.
internal abstract class Sample
{
    public abstract object Statement { get; }

    public abstract int Runs { get; }

    public abstract Answered Expected(int run);

    // Arrange the statement's required starting rows before the proof records them.
    public virtual Task PrepareAsync(Senders senders, int run) => Task.CompletedTask;

    public abstract Task<Answered> SendAsync(Senders senders, Sender sender, int run);
}

internal sealed class Sample<TArguments, TRow>(Statement<TArguments, TRow> statement, IReadOnlyList<(TArguments Arguments, Answered Expected)> runs) : Sample
    where TArguments : notnull
{
    public override object Statement => statement;

    public override int Runs => runs.Count;

    public override Answered Expected(int run) => runs[run].Expected;

    public Sample<TArguments, TRow> Or(TArguments arguments, params TRow[] rows) => new(statement, [.. runs, (arguments, Answered.OfRows(rows))]);

    public override async Task<Answered> SendAsync(Senders senders, Sender sender, int run)
    {
        var arguments = runs[run].Arguments;
        if (statement is Statement<TArguments, None> writes)
        {
            return Answered.OfWritten(
                sender switch
                {
                    Sender.Server => await senders.AsServerAsync(request => request.RunAsync(writes, arguments)),
                    Sender.SignIn => await senders.AsSignInAsync(transaction => transaction.RunAsync(writes, arguments)),
                    Sender.Master => await senders.AsMasterAsync(transaction => transaction.RunAsync(writes, arguments)),
                    _ => await senders.AsSystemAsync(transaction => transaction.RunAsync(writes, arguments)),
                }
            );
        }

        return Answered.OfRows(
            sender switch
            {
                Sender.Server => await senders.AsServerAsync(request => request.ReadAsync(statement, arguments)),
                Sender.SignIn => await senders.AsSignInAsync(transaction => transaction.ReadAsync(statement, arguments)),
                Sender.Master => await senders.AsMasterAsync(transaction => transaction.ReadAsync(statement, arguments)),
                _ => await senders.AsSystemAsync(transaction => transaction.ReadAsync(statement, arguments)),
            }
        );
    }
}

internal sealed class MembershipSample<TArguments>(MembershipWrite<TArguments> write, TArguments arguments, Actor actor, int rows) : Sample
    where TArguments : notnull
{
    public override object Statement => write;

    public override int Runs => 1;

    public override Answered Expected(int run) => Answered.OfWritten(rows);

    public override async Task<Answered> SendAsync(Senders senders, Sender sender, int run) =>
        sender == Sender.SignIn
            ? Answered.OfWritten(
                await senders.AsSignInAsync(async transaction =>
                {
                    await transaction.ActAsAsync(actor);
                    return await transaction.RunAsync(write, arguments);
                })
            )
            : throw new InvalidOperationException("a membership is written by the sign-in service alone");
}

internal abstract class SampleFile
{
    public abstract IEnumerable<Sample> Of(TwoTeams world);

    internal static Sample<TArguments, TRow> Reads<TArguments, TRow>(Statement<TArguments, TRow> statement, TArguments arguments, params TRow[] rows)
        where TArguments : notnull => new(statement, [(arguments, Answered.OfRows(rows))]);

    internal static MembershipSample<TArguments> Writes<TArguments>(MembershipWrite<TArguments> write, TArguments arguments, Actor actor, int rows)
        where TArguments : notnull => new(write, arguments, actor, rows);

    internal static Sample<TArguments, None> Writes<TArguments>(Statement<TArguments, None> statement, TArguments arguments, int rows)
        where TArguments : notnull => new(statement, [(arguments, Answered.OfWritten(rows))]);
}

internal static class ServerAloneSamples
{
    public static IReadOnlyList<Sample> Of(TwoTeams world) =>
        [
            .. typeof(SampleFile)
                .Assembly.GetTypes()
                .Where(type => type.IsSubclassOf(typeof(SampleFile)) && !type.IsAbstract)
                .OrderBy(type => type.Name, StringComparer.Ordinal)
                .SelectMany(type => ((SampleFile)Activator.CreateInstance(type)!).Of(world)),
        ];
}
