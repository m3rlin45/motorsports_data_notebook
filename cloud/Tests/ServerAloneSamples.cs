using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// One statement's sample for the server-alone proof (<see cref="ServerAlone"/>): its arguments,
/// and what it must answer or write, on the world <see cref="TwoTeams"/> plants. Most have one
/// run; a statement that answers whether something exists has a second, which only the other
/// side's rows would answer yes to.
/// </summary>
internal abstract class Sample
{
    /// <summary>The statement, as a field of the build holds it.</summary>
    public abstract object Statement { get; }

    /// <summary>How many runs it has.</summary>
    public abstract int Runs { get; }

    /// <summary>What a run must answer or write.</summary>
    public abstract Answered Expected(int run);

    /// <summary>A run, sent as <paramref name="sender"/> sends it, and committed.</summary>
    public abstract Task<Answered> SendAsync(Senders senders, Sender sender, int run);
}

/// <inheritdoc/>
internal sealed class Sample<TArguments, TRow>(Statement<TArguments, TRow> statement, IReadOnlyList<(TArguments Arguments, Answered Expected)> runs) : Sample
    where TArguments : notnull
{
    public override object Statement => statement;

    public override int Runs => runs.Count;

    public override Answered Expected(int run) => runs[run].Expected;

    /// <summary>The sample with a second run, which must answer <paramref name="rows"/>.</summary>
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

/// <summary>
/// A membership's statement's sample (<see cref="MembershipWrite{TArguments}"/>): sent by the
/// sign-in service in a transaction that names <paramref name="actor"/> first, as only such a
/// transaction sends it; its one run writes <paramref name="rows"/> rows.
/// </summary>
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

/// <summary>
/// A file of samples (#443 K10.4, the server alone): the samples of one part of the build, in a
/// file of its own under <c>ServerAloneSamples/</c>, so that the steps built side by side each add
/// a file and none edits another's. Every file is gathered by <see cref="ServerAloneSamples.Of"/>,
/// with no line written for it. A statement is sent for team A, or for the first account where it
/// crosses teams by design, on the world <see cref="TwoTeams"/> plants, in which team B's rows in
/// every team table have A's ids.
/// </summary>
internal abstract class SampleFile
{
    /// <summary>The file's samples, on the world given.</summary>
    public abstract IEnumerable<Sample> Of(TwoTeams world);

    /// <summary>A statement's sample whose one run answers <paramref name="rows"/>.</summary>
    internal static Sample<TArguments, TRow> Reads<TArguments, TRow>(Statement<TArguments, TRow> statement, TArguments arguments, params TRow[] rows)
        where TArguments : notnull => new(statement, [(arguments, Answered.OfRows(rows))]);

    /// <summary>A membership's statement's sample, sent with <paramref name="actor"/> named, whose one run writes <paramref name="rows"/> rows.</summary>
    internal static MembershipSample<TArguments> Writes<TArguments>(MembershipWrite<TArguments> write, TArguments arguments, Actor actor, int rows)
        where TArguments : notnull => new(write, arguments, actor, rows);

    /// <summary>A statement's sample whose one run writes <paramref name="rows"/> rows.</summary>
    internal static Sample<TArguments, None> Writes<TArguments>(Statement<TArguments, None> statement, TArguments arguments, int rows)
        where TArguments : notnull => new(statement, [(arguments, Answered.OfWritten(rows))]);
}

/// <summary>
/// Every statement's sample (#443 K10.4, the server alone), one each, gathered from every
/// <see cref="SampleFile"/> of the tests: a statement of the build with none, or a sample that
/// names no statement of the build, fails
/// <c>ServerAloneTests.EveryStatementOfTheBuildHasOneSampleAndEverySampleItsStatement</c>, over
/// all the files together.
/// </summary>
internal static class ServerAloneSamples
{
    /// <summary>Every file's samples, the files in the order of their names.</summary>
    public static IReadOnlyList<Sample> Of(TwoTeams world) =>
        [
            .. typeof(SampleFile)
                .Assembly.GetTypes()
                .Where(type => type.IsSubclassOf(typeof(SampleFile)) && !type.IsAbstract)
                .OrderBy(type => type.Name, StringComparer.Ordinal)
                .SelectMany(type => ((SampleFile)Activator.CreateInstance(type)!).Of(world)),
        ];
}
