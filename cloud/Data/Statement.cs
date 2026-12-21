using System.Diagnostics.CodeAnalysis;

namespace InfernoCloud.Data;

/// <summary>Compile-time SQL with typed arguments and result rows.</summary>
/// <typeparam name="TArguments">Record properties match parameter names, such as Team for @Team. Use <see cref="None"/> for no parameters.</typeparam>
/// <typeparam name="TRow">Record constructor parameters match result column names, ignoring underscores. Use <see cref="None"/> for writes that return only a row count.</typeparam>
public sealed class Statement<TArguments, TRow>
    where TArguments : notnull
{
    private Statement(string text) => Text = text;

    internal string Text { get; }

    // CA1857 enforces constant text on this factory. It does not enforce the attribute on constructors.
    public static Statement<TArguments, TRow> Of([ConstantExpected] string text) => new(text);

    public override string ToString() => Text;
}

public sealed record None
{
    public static readonly None Value = new();

    private None() { }
}
