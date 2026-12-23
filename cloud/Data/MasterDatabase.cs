namespace InfernoCloud.Data;

/// <summary>The master tool's IAP-bound sessions and operator registry. Each step is one transaction.</summary>
/// <remarks>
/// The caller passes the subject of the operator's signed IAP assertion. A subject owns one immutable
/// operator identity, including after removal. An existing local account is never selected by name.
/// Session changes and action requests take the operator account lock first, then the session
/// and action locks, so sign-out and removal serialize with approval.
/// </remarks>
/// <param name="database">The main database, signed in to as the master tool's login.</param>
/// <param name="clock">When a session is made, and so when it ends.</param>
public sealed partial class MasterDatabase(MainDatabase database, TimeProvider? clock = null)
{
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(10);

    private readonly TimeProvider time = clock ?? TimeProvider.System;

    internal const string Role = "master_role";

    public Task<MasterStep<Guid>> SignInAsync(string subject, byte[] newSessionHash, byte[]? previousSessionHash, CancellationToken cancel) =>
        database.InTransactionAsync<MasterStep<Guid>>(
            Role,
            async transaction =>
            {
                var id = Guid.CreateVersion7();
                await transaction.RunAsync(MasterSql.MakeIapAccount, new NewIapOperator(id, $"IAP operator {id:D}", subject));
                if (await transaction.ReadOptionalAsync(MasterSql.HoldIapAccount, new IapSubject(subject)) is not { } account)
                {
                    return new MasterStep<Guid>.SignedOut();
                }

                if (previousSessionHash is not null)
                {
                    await transaction.RunAsync(MasterSql.EndIapSession, new IapSession(subject, previousSessionHash));
                }

                var made = time.GetUtcNow().UtcDateTime;
                await transaction.RunAsync(
                    MasterSql.MakeSession,
                    new NewSession(Guid.CreateVersion7(), account.Id, newSessionHash, made, made + SessionLifetime)
                );
                return new MasterStep<Guid>.Done(account.Id);
            },
            cancel
        );

    public Task SignOutAsync(string subject, byte[] sessionHash, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (await transaction.ReadOptionalAsync(MasterSql.HoldIapAccount, new IapSubject(subject)) is not null)
                {
                    await transaction.RunAsync(MasterSql.EndIapSession, new IapSession(subject, sessionHash));
                }

                return true;
            },
            cancel
        );

    public Task<MasterStep<Home>> HomeAsync(string subject, byte[] sessionHash, CancellationToken cancel) =>
        database.InTransactionAsync<MasterStep<Home>>(
            Role,
            async transaction =>
            {
                if (await HeldSessionAsync(transaction, subject, sessionHash) is not { } session)
                {
                    return new MasterStep<Home>.SignedOut();
                }

                var teams = await transaction.ReadAsync(MasterSql.Teams, None.Value);
                return new MasterStep<Home>.Done(new Home(session.Name, teams));
            },
            cancel
        );

    private static async Task<SessionRow?> HeldSessionAsync(Transaction transaction, string subject, byte[] sessionHash) =>
        await transaction.ReadOptionalAsync(MasterSql.HoldIapAccount, new IapSubject(subject)) is null
            ? null
            : await transaction.ReadOptionalAsync(MasterSql.IapSessionOf, new IapSession(subject, sessionHash));

    private static MasterStep<T> Refuse<T>(string why) => new MasterStep<T>.Refused(why);
}

public sealed record RegisteredTeam(Guid Id, string Name, string Status, bool IsTest);

public sealed record Home(string Name, IReadOnlyList<RegisteredTeam> Teams);

public abstract record MasterStep<T>
{
    private MasterStep() { }

    public sealed record Done(T Made) : MasterStep<T>;

    public sealed record Refused(string Why) : MasterStep<T>;

    public sealed record SignedOut : MasterStep<T>;
}
