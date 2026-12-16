namespace InfernoCloud.Data;

/// <summary>
/// A statement that writes <c>team.membership</c>, whose every write leaves an audit row naming who
/// acted (#434 B9; #433, ruling 90). It holds its statement to itself and sends it only in a
/// transaction that has named who acts
/// (<see cref="Transaction.RunAsync{TArguments}(MembershipWrite{TArguments}, TArguments)"/>), so that
/// a step cannot write a membership without saying who did. The statement check holds every statement whose plan writes a
/// membership to being one of these, and no other statement to being one
/// (<c>StatementRule.MembershipWrite</c>): a plain statement that writes a membership fails the
/// check, and one written as this cannot be run without an actor.
/// </summary>
/// <remarks>
/// It is made from the statement's own factory, in the one expression
/// <c>new(Statement&lt;TArguments, None&gt;.Of("…"))</c>, which is how the scan of the build tells a
/// statement made for it.
/// </remarks>
internal sealed class MembershipWrite<TArguments>
    where TArguments : notnull
{
    private readonly Statement<TArguments, None> statement;

    internal MembershipWrite(Statement<TArguments, None> statement) => this.statement = statement;

    /// <summary>Sends the statement, as any other, once the transaction has named who acts.</summary>
    /// <returns>How many rows it wrote.</returns>
    /// <exception cref="InvalidOperationException">The transaction has named no actor; nothing is sent.</exception>
    internal Task<int> RunAsync(Transaction transaction, TArguments arguments) =>
        transaction.Actor is null
            ? throw new InvalidOperationException("A membership is written only in a transaction that has named who acts (Transaction.ActAsAsync).")
            : transaction.RunAsync(statement, arguments);

    /// <inheritdoc/>
    public override string ToString() => statement.Text;
}
