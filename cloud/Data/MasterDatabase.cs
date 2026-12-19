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
    /// <summary>How long an enrolment's link opens (0011's check).</summary>
    public static readonly TimeSpan EnrolmentLifetime = TimeSpan.FromMinutes(15);

    /// <summary>How long a session lasts, however it is used (0011's check).</summary>
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(10);

    /// <summary>How long a ceremony can be answered: the browser's timeout too (0011's check).</summary>
    public static readonly TimeSpan CeremonyLifetime = TimeSpan.FromMinutes(5);

    private readonly TimeProvider time = clock ?? TimeProvider.System;

    /// <summary>Now, and the end of something made now that lasts <paramref name="lasts"/>.</summary>
    private (DateTime Made, DateTime Ends) Span(TimeSpan lasts)
    {
        var now = time.GetUtcNow().UtcDateTime;
        return (now, now + lasts);
    }

    /// <summary>The role the master tool's login takes in every transaction (Schema/Roles.cs).</summary>
    internal const string Role = "master_role";

    /// <summary>
    /// How many security keys an operator must have before the tool does anything but add one
    /// (ruling 112): a key lost, or broken, must never leave the operator out.
    /// </summary>
    public const int KeysBeforeAnything = 2;

    /// <summary>The kinds of ceremony (0011's check).</summary>
    private const string EnrolmentKind = "enrolment";
    private const string SignInKind = "sign-in";
    private const string KeyApprovalKind = "key approval";
    private const string KeyRegistrationKind = "key registration";

    /// <summary>
    /// The master-enrol command (slice 8, piece B2): the live operator account of the name, made if
    /// there is none, and an enrolment of a token's hash for it, good for fifteen minutes. An account
    /// that has keys is enrolled only to replace them: they are removed, and its sessions ended, in
    /// the same transaction.
    /// </summary>
    /// <param name="name">The operator's name, as the account is to be known.</param>
    /// <param name="tokenHash">The SHA-256 of the token; the token itself never reaches the database.</param>
    /// <param name="replaceKeys">Whether an account's keys are to be replaced.</param>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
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

                // One link open at a time: an older one, not yet used, opens nothing once this is made.
                await transaction.RunAsync(MasterSql.CloseEnrolmentsOf, id);
                var (made, ends) = Span(EnrolmentLifetime);
                await transaction.RunAsync(MasterSql.MakeEnrolment, new NewEnrolment(Guid.CreateVersion7(), account.Value, tokenHash, replaceKeys, made, ends));
                return new Enrolment.Made(account.Value, accountMade, replaceKeys ? keys : 0);
            },
            cancel
        );

    /// <summary>
    /// Opens an enrolment's registration: the enrolment of the token's hash must be unused and
    /// unexpired, of a live account with no key; <paramref name="begin"/> (the passkey library)
    /// makes the options for that account, and the ceremony keeps its state, bound to the enrolment.
    /// Nothing is written otherwise.
    /// </summary>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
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

    /// <summary>
    /// Opens a sign-in: <paramref name="begin"/> (the passkey library) makes the options for a
    /// discoverable key, for nobody, and the ceremony keeps its state.
    /// </summary>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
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

    /// <summary>
    /// Finishes a sign-in, in order: the ceremony is spent; <paramref name="verify"/> must accept the
    /// answer against the key the database holds; the key's account is held; the key's counter must rise, or stay at zero, and
    /// is written with its last use; then a session.
    /// </summary>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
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

    /// <summary>Ends the session of a token's hash, if it is live; nothing otherwise.</summary>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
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

    /// <summary>
    /// The home page of a live session: the operator, their keys, and, once they have
    /// <see cref="KeysBeforeAnything"/>, the registry of teams. Nothing is written.
    /// </summary>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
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

    /// <summary>
    /// Opens the approval of a new key: in a live session, <paramref name="begin"/> (the passkey
    /// library) makes the options of an assertion by one of the operator's keys, and the ceremony
    /// keeps its state, bound to the operator and the session.
    /// </summary>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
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

    /// <summary>
    /// Approves a new key, in order: the session's account is held, and the session must be live; the
    /// approval's ceremony of that session is spent; <paramref name="verify"/> must accept the answer, by a key of the session's operator,
    /// whose counter must rise; the operator must have a free place; then <paramref name="begin"/>
    /// (the passkey library) makes the new key's registration, which excludes the keys the operator
    /// has, and its ceremony follows the approval.
    /// </summary>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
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

    /// <summary>
    /// Adds the key an approval let in, in order: the session's account is held, and the session must
    /// be live; the registration's ceremony of that session is spent; <paramref name="verify"/> must accept the answer,
    /// for the session's operator; the key goes in the first free place.
    /// </summary>
    /// <returns>The key's place.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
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

    /// <summary>The live session of a token's hash, its account held first; null where there is none.</summary>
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

/// <summary>The lookups, as statements in a transaction of the master tool's.</summary>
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

/// <summary>A key as the tool shows it: its place and its times (UTC), nothing that identifies it.</summary>
public sealed record KeyShown(short Place, DateTime CreatedAt, DateTime? LastUsedAt);

/// <summary>A team of the registry.</summary>
public sealed record RegisteredTeam(Guid Id, string Name, string Status);

/// <summary>The home page: the operator's name, their keys, and the registry where they have enough keys (null otherwise).</summary>
public sealed record Home(string Name, IReadOnlyList<KeyShown> Keys, IReadOnlyList<RegisteredTeam>? Teams);

/// <summary>A ceremony opened: its id, and the options the library made for the page.</summary>
public sealed record CeremonyOpened(Guid Ceremony, string OptionsJson);

/// <summary>What the master-enrol command did.</summary>
public abstract record Enrolment
{
    private Enrolment() { }

    /// <summary>The enrolment is made, for the account; the account too, where it was new; and the keys it replaced, removed.</summary>
    public sealed record Made(Guid Account, bool AccountMade, long KeysRemoved) : Enrolment;

    /// <summary>The account has keys, and was not enrolled to replace them: nothing is written.</summary>
    public sealed record HasKeys(Guid Account, long Keys) : Enrolment;
}

/// <summary>What a step of the master tool's ended as.</summary>
public abstract record MasterStep<T>
{
    private MasterStep() { }

    /// <summary>It was done: what it made.</summary>
    public sealed record Done(T Made) : MasterStep<T>;

    /// <summary>It was refused, for the reason given, which goes to the log and never to the page.</summary>
    public sealed record Refused(string Why) : MasterStep<T>;

    /// <summary>The session it was asked in is not live (unknown, ended or expired): the page signs in again.</summary>
    public sealed record SignedOut : MasterStep<T>;
}
