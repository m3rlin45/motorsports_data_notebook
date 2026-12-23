namespace InfernoCloud.Data;

public sealed partial class SignInDatabase
{
    /// <summary>
    /// Holds a message's link for a test address (#977), in a transaction of its own: for a message
    /// that would be sent once what it is about has committed (a recovery, a change of address).
    /// </summary>
    /// <param name="kind">One of <see cref="HeldMail.Kinds"/>.</param>
    /// <exception cref="DatabaseException">The database refused or could not be reached; its message holds neither the address nor the link.</exception>
    public Task HoldMailAsync(string kind, string address, string link, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                await HoldMailAsync(transaction, kind, address, link);
                return true;
            },
            cancel
        );

    // The same in the caller's transaction, so that what the link opens and the held link are there together or not at all.
    private static Task HoldMailAsync(Transaction transaction, string kind, string address, string link) =>
        transaction.RunAsync(SignInSql.HoldMail, new MailToHold(Guid.CreateVersion7(), kind, address, link));
}
