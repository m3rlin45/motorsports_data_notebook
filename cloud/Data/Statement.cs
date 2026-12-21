using System.Diagnostics.CodeAnalysis;

namespace InfernoCloud.Data;

/// <summary>Compile-time SQL with typed arguments and result rows.</summary>
/// <typeparam name="TArguments">Record properties match parameter names, such as Team for @Team. Use <see cref="None"/> for no parameters.</typeparam>
/// <typeparam name="TRow">Record constructor parameters match result column names, ignoring underscores. Use <see cref="None"/> for writes that return only a row count.</typeparam>
public sealed class Statement<TArguments, TRow>
    where TArguments : notnull
{
    private Statement(string text, Security? classification)
    {
        Text = text;
        Classification = classification;
    }

    internal string Text { get; }

    // Null means a read. Writes must explicitly declare their security classification.
    internal Security? Classification { get; }

    // CA1857 enforces constant arguments on the factories. It does not enforce the attribute on constructors.
    public static Statement<TArguments, TRow> Read([ConstantExpected] string text) => new(text, null);

    public static Statement<TArguments, TRow> Write([ConstantExpected] Security classification, [ConstantExpected] string text) =>
        classification is Security.Ordinary or Security.Critical
            ? new(text, classification)
            : throw new ArgumentOutOfRangeException(nameof(classification));

    public override string ToString() => Text;
}

/// <summary>
/// Whether a write changes permissions or standing security state that must be protected
/// independently of the ordinary database recovery point.
/// </summary>
public enum Security
{
    Ordinary = 1,
    Critical = 2,
}

public sealed record None
{
    public static readonly None Value = new();

    private None() { }
}
