namespace InfernoCloud.Data;

public sealed partial class MasterDatabase
{
    /// <summary>The newest link held for a test address on staging (#977), of one of <see cref="HeldMail.Kinds"/>.</summary>
    public Task<MasterStep<string>> HeldLinkAsync(string subject, byte[] sessionHash, string address, string kind, CancellationToken cancel) =>
        database.InTransactionAsync<MasterStep<string>>(
            Role,
            async transaction =>
            {
                if (await HeldSessionAsync(transaction, subject, sessionHash) is null)
                {
                    return new MasterStep<string>.SignedOut();
                }

                return await transaction.ReadOptionalAsync(MasterSql.NewestHeldLink, new HeldMailOf(address, kind)) is { } held
                    ? new MasterStep<string>.Done(held.Link)
                    : Refuse<string>("no link of the kind is held for the address");
            },
            cancel
        );
}
