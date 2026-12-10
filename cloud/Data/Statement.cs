using System.Diagnostics.CodeAnalysis;

namespace InfernoCloud.Data;

/// <summary>
/// A statement a program may send the main database (#443 K10.4): its text, fixed when the program
/// is compiled, with the record of its arguments and the record of a row it answers. Every
/// statement is a constant in a statements file of the data layer; it cannot be built from
/// strings at run time.
/// </summary>
/// <typeparam name="TArguments">
/// What it is given: a record whose properties are its parameters, by name (<c>@Team</c> is the
/// property <c>Team</c>). <see cref="None"/> for none.
/// </typeparam>
/// <typeparam name="TRow">
/// What a row of its answer is: a record whose constructor takes the columns, by name, an
/// underscore read as nothing (<c>has_account</c> is <c>HasAccount</c>; <see cref="Transaction"/>).
/// <see cref="None"/> for a statement that answers no rows, which is run for the number of rows it
/// wrote.
/// </typeparam>
public sealed class Statement<TArguments, TRow>
    where TArguments : notnull
{
    private Statement(string text) => Text = text;

    /// <summary>The text sent to the database.</summary>
    internal string Text { get; }

    /// <summary>
    /// The one way to make a statement. Its text must be a constant: the analyser's finding on a
    /// value that is not (CA1857) is an error in every project of the cloud services
    /// (<c>Directory.Build.props</c>). The attribute is not enforced on a constructor, which is why
    /// the constructor is private.
    /// </summary>
    public static Statement<TArguments, TRow> Of([ConstantExpected] string text) => new(text);

    /// <inheritdoc/>
    public override string ToString() => Text;
}

/// <summary>A statement's arguments when it has none, or its row when it answers none.</summary>
public sealed record None
{
    /// <summary>The one value.</summary>
    public static readonly None Value = new();

    private None() { }
}
