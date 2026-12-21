namespace InfernoCloud.Data;

/// <summary>
/// The master tool's way to the main database (#434 B9; slice 8, piece B2): its role, its
/// operators' enrolment, sign-in, sessions and security keys, and the registry it shows. Every
/// method is one transaction.
/// </summary>
/// <remarks>
/// <para>
/// An operator signs in with a security key and nothing else (#433, ruling 112: two physical keys,
/// one in use and one to spare). The first key is added under an enrolment, which a command makes
/// from a token made on the operator's own machine (<see cref="EnrolAsync"/>); every later key
/// under a touch of a key the operator has (<see cref="ApproveKeyAsync"/>). Until the account has
/// <see cref="KeysBeforeAnything"/>, the tool does nothing but let the operator add one.
/// </para>
/// <para>
/// Lock order: the operator account is held before any row of its keys, sessions or enrolments is
/// locked or written, by every step and by the master-enrol command, which removes keys and ends
/// sessions; so steps of one operator take turns and none waits for a row another holds while
/// holding one that other waits for. A step in a session holds the account through the session's
/// token (<c>HoldAccountOfSession</c>) and then reads the session live. A ceremony is spent before
/// the hold by an enrolment or a sign-in, which learn the account from it, and after the hold by a
/// key's approval or registration, which hold the account through their session first; nothing but
/// its own spend locks a ceremony's row, and the command never touches one, so neither order waits
/// on another's. Reading takes no lock but the home page's share of its session's row.
/// </para>
/// </remarks>
/// <param name="database">The main database, signed in to as the master tool's login.</param>
/// <param name="clock">When a row is made, and so when it ends: the system's, or a test's.</param>
public sealed partial class MasterDatabase(MainDatabase database, TimeProvider? clock = null)
{
    public static readonly TimeSpan EnrolmentLifetime = TimeSpan.FromMinutes(15);

    public static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(10);

    public static readonly TimeSpan CeremonyLifetime = TimeSpan.FromMinutes(5);

    private readonly TimeProvider time = clock ?? TimeProvider.System;

    private (DateTime Made, DateTime Ends) Span(TimeSpan lasts)
    {
        var now = time.GetUtcNow().UtcDateTime;
        return (now, now + lasts);
    }

    internal const string Role = "master_role";

    // How many security keys an operator must have before the tool does anything but add one (ruling 112): a key
    // lost, or broken, must never leave the operator out.
    public const int KeysBeforeAnything = 2;

    private const string EnrolmentKind = "enrolment";
    private const string SignInKind = "sign-in";
    private const string KeyApprovalKind = "key approval";
    private const string KeyRegistrationKind = "key registration";

    public Task<Enrolment> EnrolAsync(string name, byte[] tokenHash, bool replaceKeys, CancellationToken cancel) =>
        database.InTransactionAsync<Enrolment>(
            Role,
            async transaction =>
            {
                var accountMade = false;
                var account = (await transaction.ReadOptionalAsync(MasterSql.HoldAccountByName, new OperatorName(name)))?.Id;
                if (account is null)
                {
                    account = Guid.CreateVersion7();
                    await transaction.RunAsync(MasterSql.MakeAccount, new NewOperator(account.Value, name));
                    accountMade = true;
                }

                var id = new OperatorId(account.Value);
                var keys = (await transaction.ReadOneAsync(MasterSql.KeyCountOf, id)).Keys;
                if (keys > 0 && !replaceKeys)
                {
                    return new Enrolment.HasKeys(account.Value, keys);
                }

                if (replaceKeys)
                {
                    await transaction.RunAsync(MasterSql.RemoveKeys, id);
                    await transaction.RunAsync(MasterSql.EndSessionsOf, id);
                }

                await transaction.RunAsync(MasterSql.CloseEnrolmentsOf, id);
                var (made, ends) = Span(EnrolmentLifetime);
                await transaction.RunAsync(MasterSql.MakeEnrolment, new NewEnrolment(Guid.CreateVersion7(), account.Value, tokenHash, replaceKeys, made, ends));
                return new Enrolment.Made(account.Value, accountMade, replaceKeys ? keys : 0);
            },
            cancel
        );

    public Task<MasterStep<CeremonyOpened>> OpenEnrolmentAsync(
        byte[] tokenHash,
        Func<Registrant, IPasskeyLookups, Task<RegistrationCeremony>> begin,
        CancellationToken cancel
    ) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (await transaction.ReadOptionalAsync(MasterSql.EnrolmentToOpen, new TokenHash(tokenHash)) is not { } enrolment)
                {
                    return Refuse<CeremonyOpened>("no enrolment of the token is open: unknown, used, expired, or its account has a key");
                }

                var made = await begin(new Registrant(enrolment.OperatorId, enrolment.Name, enrolment.Name), new OperatorKeyLookups(transaction));
                var ceremony = Guid.CreateVersion7();
                await transaction.RunAsync(
                    MasterSql.BeginCeremony,
                    Ceremony(ceremony, EnrolmentKind, made.State, enrolment.OperatorId, enrolment.Id, null, null)
                );
                return new MasterStep<CeremonyOpened>.Done(new CeremonyOpened(ceremony, made.OptionsJson));
            },
            cancel
        );

    /// <summary>
    /// Finishes an enrolment, in order: the ceremony is spent; the account is held, and the
    /// enrolment, which must still be unused and unexpired; the account must have no key;
    /// <paramref name="verify"/> must accept the answer, for that account; then the key in place 1,
    /// the enrolment used, and a session.
    /// </summary>
    /// <remarks>
    /// A refusal commits the ceremony spent and nothing else: the enrolment stays open for another
    /// touch until it expires. Two answers to one enrolment wait on its row, and the second finds it
    /// used.
    /// </remarks>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<MasterStep<Guid>> FinishEnrolmentAsync(
        Guid ceremony,
        Func<string, IPasskeyLookups, Task<VerifiedPasskey?>> verify,
        byte[] sessionHash,
        CancellationToken cancel
    ) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (
                    await transaction.ReadOptionalAsync(MasterSql.SpendCeremony, new CeremonyToSpend(ceremony, EnrolmentKind, null)) is not
                    { OperatorId: { } account, EnrolmentId: { } enrolment } spent
                )
                {
                    return Refuse<Guid>("the ceremony is not open: unknown, used, expired or not an enrolment's");
                }

                if (await transaction.ReadOptionalAsync(MasterSql.HoldAccount, new OperatorId(account)) is null)
                {
                    return Refuse<Guid>("the account is removed");
                }

                if (await transaction.ReadOptionalAsync(MasterSql.HoldEnrolment, new EnrolmentId(enrolment)) is null)
                {
                    return Refuse<Guid>("the enrolment is used or expired");
                }

                if ((await transaction.ReadOneAsync(MasterSql.KeyCountOf, new OperatorId(account))).Keys > 0)
                {
                    return Refuse<Guid>("the account has a key: a further key is added under a touch of it");
                }

                if (await verify(spent.State, new OperatorKeyLookups(transaction)) is not { } key)
                {
                    return Refuse<Guid>("the passkey library refused the answer, or it is not a hardware key's");
                }

                if (key.Account != account)
                {
                    return Refuse<Guid>("the answer is for another account than the enrolment's");
                }

                await SaveAsync(transaction, account, 1, key);
                await transaction.RunAsync(MasterSql.CloseEnrolmentsOf, new OperatorId(account));
                await transaction.RunAsync(MasterSql.MakeSession, Session(account, sessionHash));
                return new MasterStep<Guid>.Done(account);
            },
            cancel
        );

    public Task<CeremonyOpened> OpenSignInAsync(Func<IPasskeyLookups, Task<SignInCeremony>> begin, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                var made = await begin(new OperatorKeyLookups(transaction));
                var ceremony = Guid.CreateVersion7();
                await transaction.RunAsync(MasterSql.BeginCeremony, Ceremony(ceremony, SignInKind, made.State, null, null, null, null));
                return new CeremonyOpened(ceremony, made.OptionsJson);
            },
            cancel
        );

    public Task<MasterStep<Guid>> FinishSignInAsync(
        Guid ceremony,
        Func<string, IPasskeyLookups, Task<AssertedPasskey?>> verify,
        byte[] sessionHash,
        CancellationToken cancel
    ) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (await transaction.ReadOptionalAsync(MasterSql.SpendCeremony, new CeremonyToSpend(ceremony, SignInKind, null)) is not { } spent)
                {
                    return Refuse<Guid>("the ceremony is not open: unknown, used, expired or not a sign-in's");
                }

                if (await verify(spent.State, new OperatorKeyLookups(transaction)) is not { } key)
                {
                    return Refuse<Guid>("the passkey library refused the answer");
                }

                if (await transaction.ReadOptionalAsync(MasterSql.HoldAccount, new OperatorId(key.Account)) is null)
                {
                    return Refuse<Guid>("the account is removed");
                }

                if (await transaction.ReadOptionalAsync(MasterSql.MoveKeyCount, new PasskeyUse(key.Account, key.CredentialId, key.SignCount)) is null)
                {
                    return Refuse<Guid>("the key's counter did not rise above the one stored, or the key is gone");
                }

                await transaction.RunAsync(MasterSql.MakeSession, Session(key.Account, sessionHash));
                return new MasterStep<Guid>.Done(key.Account);
            },
            cancel
        );

    public Task SignOutAsync(byte[] sessionHash, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                await transaction.RunAsync(MasterSql.EndSession, new TokenHash(sessionHash));
                return true;
            },
            cancel
        );

    public Task<MasterStep<Home>> HomeAsync(byte[] sessionHash, CancellationToken cancel) =>
        database.InTransactionAsync<MasterStep<Home>>(
            Role,
            async transaction =>
            {
                if (await transaction.ReadOptionalAsync(MasterSql.SessionOf, new TokenHash(sessionHash)) is not { } session)
                {
                    return new MasterStep<Home>.SignedOut();
                }

                var keys = await transaction.ReadAsync(MasterSql.KeysShown, new OperatorId(session.OperatorId));
                IReadOnlyList<RegisteredTeam>? teams = keys.Count >= KeysBeforeAnything ? await transaction.ReadAsync(MasterSql.Teams, None.Value) : null;
                return new MasterStep<Home>.Done(new Home(session.Name, keys, teams));
            },
            cancel
        );

    public Task<MasterStep<CeremonyOpened>> OpenKeyApprovalAsync(
        byte[] sessionHash,
        Func<Guid, IPasskeyLookups, Task<SignInCeremony>> begin,
        CancellationToken cancel
    ) =>
        database.InTransactionAsync<MasterStep<CeremonyOpened>>(
            Role,
            async transaction =>
            {
                if (await HeldSessionAsync(transaction, sessionHash) is not { } session)
                {
                    return new MasterStep<CeremonyOpened>.SignedOut();
                }

                var made = await begin(session.OperatorId, new OperatorKeyLookups(transaction));
                var ceremony = Guid.CreateVersion7();
                await transaction.RunAsync(
                    MasterSql.BeginCeremony,
                    Ceremony(ceremony, KeyApprovalKind, made.State, session.OperatorId, null, session.Id, null)
                );
                return new MasterStep<CeremonyOpened>.Done(new CeremonyOpened(ceremony, made.OptionsJson));
            },
            cancel
        );

    public Task<MasterStep<CeremonyOpened>> ApproveKeyAsync(
        byte[] sessionHash,
        Guid ceremony,
        Func<string, IPasskeyLookups, Task<AssertedPasskey?>> verify,
        Func<Registrant, IPasskeyLookups, Task<RegistrationCeremony>> begin,
        CancellationToken cancel
    ) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (await HeldSessionAsync(transaction, sessionHash) is not { } session)
                {
                    return new MasterStep<CeremonyOpened>.SignedOut();
                }

                if (
                    await transaction.ReadOptionalAsync(MasterSql.SpendCeremony, new CeremonyToSpend(ceremony, KeyApprovalKind, session.Id)) is not
                    { } spent
                )
                {
                    return Refuse<CeremonyOpened>("the ceremony is not open: unknown, used, expired, or not this session's approval");
                }

                if (await verify(spent.State, new OperatorKeyLookups(transaction)) is not { } key || key.Account != session.OperatorId)
                {
                    return Refuse<CeremonyOpened>("the passkey library refused the answer, or it is another operator's key");
                }

                if (await transaction.ReadOptionalAsync(MasterSql.MoveKeyCount, new PasskeyUse(key.Account, key.CredentialId, key.SignCount)) is null)
                {
                    return Refuse<CeremonyOpened>("the key's counter did not rise above the one stored, or the key is gone");
                }

                if ((await transaction.ReadOneAsync(MasterSql.FreePlaceOf, new OperatorId(session.OperatorId))).Place is null)
                {
                    return Refuse<CeremonyOpened>("the operator has four keys, which is the most");
                }

                var made = await begin(new Registrant(session.OperatorId, session.Name, session.Name), new OperatorKeyLookups(transaction));
                var registration = Guid.CreateVersion7();
                await transaction.RunAsync(
                    MasterSql.BeginCeremony,
                    Ceremony(registration, KeyRegistrationKind, made.State, session.OperatorId, null, session.Id, ceremony)
                );
                return new MasterStep<CeremonyOpened>.Done(new CeremonyOpened(registration, made.OptionsJson));
            },
            cancel
        );

    // Adds the key an approval let in, in order: the session's account is held, and the session must be live; the
    // registration's ceremony of that session is spent; `verify` must accept the answer, for the session's
    // operator; the key goes in the first free place. The key's place. DatabaseException: The database refused or
    // could not be reached.
    public Task<MasterStep<int>> AddKeyAsync(
        byte[] sessionHash,
        Guid ceremony,
        Func<string, IPasskeyLookups, Task<VerifiedPasskey?>> verify,
        CancellationToken cancel
    ) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (await HeldSessionAsync(transaction, sessionHash) is not { } session)
                {
                    return new MasterStep<int>.SignedOut();
                }

                if (
                    await transaction.ReadOptionalAsync(MasterSql.SpendCeremony, new CeremonyToSpend(ceremony, KeyRegistrationKind, session.Id)) is not
                    { } spent
                )
                {
                    return Refuse<int>("the ceremony is not open: unknown, used, expired, or not this session's registration");
                }

                if (await verify(spent.State, new OperatorKeyLookups(transaction)) is not { } key || key.Account != session.OperatorId)
                {
                    return Refuse<int>("the passkey library refused the answer, it is not a hardware key's, or it is for another account");
                }

                if ((await transaction.ReadOneAsync(MasterSql.FreePlaceOf, new OperatorId(session.OperatorId))).Place is not { } place)
                {
                    return Refuse<int>("the operator has four keys, which is the most");
                }

                await SaveAsync(transaction, session.OperatorId, place, key);
                return new MasterStep<int>.Done(place);
            },
            cancel
        );

    private NewCeremony Ceremony(Guid id, string kind, string state, Guid? account, Guid? enrolment, Guid? session, Guid? approval)
    {
        var (made, ends) = Span(CeremonyLifetime);
        return new NewCeremony(id, kind, state, account, enrolment, session, approval, made, ends);
    }

    private NewSession Session(Guid account, byte[] sessionHash)
    {
        var (made, ends) = Span(SessionLifetime);
        return new NewSession(Guid.CreateVersion7(), account, sessionHash, made, ends);
    }

    private static async Task<SessionRow?> HeldSessionAsync(Transaction transaction, byte[] sessionHash) =>
        await transaction.ReadOptionalAsync(MasterSql.HoldAccountOfSession, new TokenHash(sessionHash)) is null
            ? null
            : await transaction.ReadOptionalAsync(MasterSql.SessionOf, new TokenHash(sessionHash));

    private static Task SaveAsync(Transaction transaction, Guid account, short place, VerifiedPasskey key) =>
        transaction.RunAsync(
            MasterSql.SaveKey,
            new NewKey(Guid.CreateVersion7(), account, place, key.CredentialId, key.PublicKey, key.SignCount, key.IsBackupEligible, key.Transports)
        );

    private static MasterStep<T> Refuse<T>(string why) => new MasterStep<T>.Refused(why);
}

internal sealed class OperatorKeyLookups(Transaction transaction) : IPasskeyLookups
{
    public async Task<bool> AccountExistsAsync(Guid account) =>
        (await transaction.ReadOneAsync(MasterSql.AccountExists, new AccountId(account))).IsTaken;

    public async Task<Guid?> AccountOfCredentialAsync(byte[] credentialId) =>
        (await transaction.ReadOptionalAsync(MasterSql.AccountOfKey, new CredentialKey(credentialId)))?.OperatorId;

    public Task<StoredPasskey?> PasskeyOfAsync(Guid account, byte[] credentialId) =>
        transaction.ReadOptionalAsync(MasterSql.KeyOfAccount, new PasskeyKey(account, credentialId));

    public Task<IReadOnlyList<KeptPasskey>> PasskeysOfAsync(Guid account) => transaction.ReadAsync(MasterSql.KeysForLibrary, new OperatorId(account));
}

public sealed record KeyShown(short Place, DateTime CreatedAt, DateTime? LastUsedAt);

public sealed record RegisteredTeam(Guid Id, string Name, string Status);

/// <summary>The home page: the operator's name, their keys, and the registry where they have enough keys (null otherwise).</summary>
public sealed record Home(string Name, IReadOnlyList<KeyShown> Keys, IReadOnlyList<RegisteredTeam>? Teams);

public sealed record CeremonyOpened(Guid Ceremony, string OptionsJson);

public abstract record Enrolment
{
    private Enrolment() { }

    public sealed record Made(Guid Account, bool AccountMade, long KeysRemoved) : Enrolment;

    public sealed record HasKeys(Guid Account, long Keys) : Enrolment;
}

public abstract record MasterStep<T>
{
    private MasterStep() { }

    public sealed record Done(T Made) : MasterStep<T>;

    public sealed record Refused(string Why) : MasterStep<T>;

    public sealed record SignedOut : MasterStep<T>;
}
