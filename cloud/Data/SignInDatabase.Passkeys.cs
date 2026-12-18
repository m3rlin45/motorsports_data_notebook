namespace InfernoCloud.Data;

// Several passkeys for one account (#434 B2): a passkey added on the account's page, given another
// name, or removed. The account's row is held first, as a recovery and a deletion of the account
// hold it (see the class's remarks), so that these steps and those run in a line.
public sealed partial class SignInDatabase
{
    /// <summary>How many passkeys an account may have: its places, 1 to 10 (0003).</summary>
    public const int MostPasskeys = 10;

    /// <summary>
    /// Opens a ceremony to add a passkey to the account of <paramref name="pass"/>, in one
    /// transaction: the account's row held (<c>for no key update</c>) and the pass read again
    /// under it, which must be the account's own, unexpired, and made by its passkey within the last
    /// two minutes (<see cref="PassTimes.FreshFor"/>); <paramref name="address"/> must be the
    /// account's address as it is now, so that another account's passkey, offered on a shared
    /// device, opens nothing for it; the account must have fewer than ten passkeys. Then
    /// <paramref name="begin"/> (the passkey library) is given the account and makes the options,
    /// which name its passkeys as excluded, and its state; the ceremony keeps the state, bound to
    /// the account, single use, until <paramref name="ends"/>.
    /// </summary>
    /// <returns>The ceremony and its options, or a refusal with its reason for the log; nothing is written then.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<SignInStep<NewPasskeyOpening>> BeginNewPasskeyAsync(
        byte[] pass,
        string address,
        DateTimeOffset ends,
        Func<Registrant, IPasskeyLookups, Task<RegistrationCeremony>> begin,
        CancellationToken cancel
    ) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (await HoldAccountOfPassAsync(transaction, pass, SignInSql.HoldAccount) is not { UserId: var user })
                {
                    return Refuse<NewPasskeyOpening>("the pass is not an account's pass that is unexpired");
                }

                if (!(await transaction.ReadOneAsync(SignInSql.PassIsFresh, PassFreshness.Of(pass))).IsTaken)
                {
                    return Refuse<NewPasskeyOpening>("the pass was not made within the last two minutes: adding a passkey takes the passkey again");
                }

                var account = new AccountId(user);
                var email = (await transaction.ReadOneAsync(SignInSql.AddressOfAccount, account)).Email;
                if (email != address)
                {
                    return Refuse<NewPasskeyOpening>("the address the page showed is not the account's: another account's passkey, or the address changed since");
                }

                if ((await transaction.ReadOneAsync(SignInSql.PasskeysCount, account)).Count >= MostPasskeys)
                {
                    return Refuse<NewPasskeyOpening>("the account has ten passkeys");
                }

                var ceremony = await begin(new Registrant(user, email, email), new PasskeyLookups(transaction));
                var id = Guid.CreateVersion7();
                await transaction.RunAsync(SignInSql.BeginNewPasskey, new NewPasskeyCeremony(id, ceremony.State, user, ends));
                return new SignInStep<NewPasskeyOpening>.Done(new NewPasskeyOpening(user, id, ceremony.OptionsJson));
            },
            cancel
        );

    /// <summary>
    /// Adds a passkey to the account of <paramref name="pass"/>, in one transaction, in order:
    /// <list type="number">
    /// <item>the account's row held and the pass read again, which must be the account's own and
    /// unexpired: the ceremony was begun with it fresh, within its own five minutes;</item>
    /// <item>fewer than ten passkeys;</item>
    /// <item>the ceremony, used by the one update that finds it a ceremony to add a passkey to this
    /// account, unused and unexpired, before anything is verified;</item>
    /// <item><paramref name="verify"/> (the passkey library) must accept the answer against the
    /// ceremony's state, and its user handle must be the account;</item>
    /// <item>the passkey saved in the lowest free place, with <paramref name="label"/>, unless its
    /// credential's id is saved already (refused), and the account's security event, which names
    /// the passkey by its id alone.</item>
    /// </list>
    /// </summary>
    /// <remarks>
    /// A refusal before the ceremony is used writes nothing, and leaves the ceremony to be used; a
    /// refusal after it commits the ceremony's use and nothing else. Nothing else is ended: the
    /// account's sign-ins and passes go on.
    /// </remarks>
    /// <param name="label">The name its user gave it, trimmed and held to its rules by the caller; null where none was given.</param>
    /// <returns>The passkey added and the account's passkeys, or a refusal with its reason for the log.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<SignInStep<PasskeyAdded>> AddPasskeyAsync(
        byte[] pass,
        Guid ceremony,
        string? label,
        Func<string, IPasskeyLookups, Task<VerifiedPasskey?>> verify,
        CancellationToken cancel
    ) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (await HoldAccountOfPassAsync(transaction, pass, SignInSql.HoldAccount) is not { UserId: var user })
                {
                    return Refuse<PasskeyAdded>("the pass is not an account's pass that is unexpired");
                }

                var account = new AccountId(user);
                if ((await transaction.ReadOneAsync(SignInSql.PasskeysCount, account)).Count >= MostPasskeys)
                {
                    return Refuse<PasskeyAdded>("the account has ten passkeys");
                }

                if (await transaction.ReadOptionalAsync(SignInSql.SpendNewPasskeyCeremony, new CeremonyOf(ceremony, user)) is not { } spent)
                {
                    return Refuse<PasskeyAdded>("the ceremony is not open: unknown, used, expired, of another kind or another account's");
                }

                if (await verify(spent.State, new PasskeyLookups(transaction)) is not { } passkey)
                {
                    return Refuse<PasskeyAdded>("the passkey library refused the answer");
                }

                if (passkey.Account != user)
                {
                    return Refuse<PasskeyAdded>("the passkey's user handle is another account's than the pass's");
                }

                var id = Guid.CreateVersion7();
                if (
                    await transaction.ReadOptionalAsync(
                        SignInSql.AddPasskey,
                        new NewPasskey(
                            id,
                            user,
                            label,
                            passkey.CredentialId,
                            passkey.PublicKey,
                            passkey.SignCount,
                            passkey.IsBackupEligible,
                            passkey.Transports
                        )
                    )
                    is not { } placed
                )
                {
                    // A place is not met under the hold, where the count was read: the place's key
                    // is the cap. The credential's id is met where another step saved it after the
                    // library looked: refused all the same, the ceremony spent.
                    return await transaction.ReadOptionalAsync(SignInSql.AccountOfCredential, new CredentialKey(passkey.CredentialId)) is null
                        ? Refuse<PasskeyAdded>("the account has no free place for a passkey")
                        : Refuse<PasskeyAdded>("the passkey's credential id is saved already");
                }

                await transaction.RunAsync(SignInSql.RecordPasskeyAdded, new SecurityEvent(Guid.CreateVersion7(), user, $"passkey {id}"));
                return new SignInStep<PasskeyAdded>.Done(new PasskeyAdded(user, id, placed.Place, await PasskeysAsync(transaction, account)));
            },
            cancel
        );

    /// <summary>
    /// Gives a passkey of the account of <paramref name="pass"/> another name: the account's row
    /// shared, as the account's page shares it, and the pass read again, which must be the
    /// account's own and unexpired; then the passkey's row, which must be the account's. No event
    /// is written.
    /// </summary>
    /// <param name="label">The name, trimmed and held to its rules by the caller.</param>
    /// <returns>The account's passkeys, or a refusal with its reason for the log; nothing is written then.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<SignInStep<AccountPasskeys>> RenamePasskeyAsync(byte[] pass, Guid passkey, string label, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (await HeldPassAsync(transaction, pass) is not { IsOpen: true, TeamId: null } held)
                {
                    return Refuse<AccountPasskeys>("the pass is not an account's pass that is unexpired");
                }

                if (await transaction.ReadOptionalAsync(SignInSql.RenamePasskey, new PasskeyName(held.UserId, passkey, label)) is null)
                {
                    return Refuse<AccountPasskeys>("the account has no such passkey");
                }

                return new SignInStep<AccountPasskeys>.Done(
                    new AccountPasskeys(held.UserId, await PasskeysAsync(transaction, new AccountId(held.UserId)))
                );
            },
            cancel
        );

    /// <summary>
    /// Removes a passkey of the account of <paramref name="pass"/>, in one transaction, in order:
    /// <list type="number">
    /// <item>the account's row held and the pass read again, which must be the account's own,
    /// unexpired, and made by its passkey within the last two minutes;</item>
    /// <item>the account's passkeys held (<c>for update</c>), so that a sign-in that moved the
    /// counter of one of them first ends first, and counted under that hold: the passkey must be
    /// one of them, and where it is the last, nothing is written and the answer says so;</item>
    /// <item>the passkey removed, and what a recovery ends, ended: every pass of the account
    /// deleted (the page's own among them), every code not yet redeemed used, every sign-in
    /// revoked, since no sign-in says which passkey made it and a passkey removed is most often a
    /// device lost;</item>
    /// <item>the account's security event, which names the passkey by its id alone.</item>
    /// </list>
    /// </summary>
    /// <param name="most">How many of the account's events at most the answer carries: the page has no pass to read them with after a removal.</param>
    /// <returns>What came of it, the account's passkeys that remain and its events, or a refusal with its reason for the log; nothing is written then.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<SignInStep<PasskeyRemoval>> RemovePasskeyAsync(byte[] pass, Guid passkey, int most, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (await HoldAccountOfPassAsync(transaction, pass, SignInSql.HoldAccount) is not { UserId: var user })
                {
                    return Refuse<PasskeyRemoval>("the pass is not an account's pass that is unexpired");
                }

                if (!(await transaction.ReadOneAsync(SignInSql.PassIsFresh, PassFreshness.Of(pass))).IsTaken)
                {
                    return Refuse<PasskeyRemoval>("the pass was not made within the last two minutes: removing a passkey takes the passkey again");
                }

                var account = new AccountId(user);
                var held = await transaction.ReadAsync(SignInSql.HoldPasskeysOfAccount, account);
                if (!held.Any(each => each.Id == passkey))
                {
                    return Refuse<PasskeyRemoval>("the account has no such passkey");
                }

                if (held.Count == 1)
                {
                    // Nothing is written by then; rolled back all the same, so that it stays so.
                    var kept = await PasskeysAsync(transaction, account);
                    var events = await EventsAsync(transaction, user, most);
                    transaction.Abandon();
                    return new SignInStep<PasskeyRemoval>.Done(new PasskeyRemoval(user, Removed: false, kept, events, 0, 0, 0));
                }

                if (await transaction.ReadOptionalAsync(SignInSql.RemovePasskey, new PasskeyOf(user, passkey)) is null)
                {
                    throw new InvalidOperationException("A passkey held under the account's hold was not there to remove.");
                }

                var passes = await transaction.ReadAsync(SignInSql.RemovePasses, account);
                var codes = await transaction.ReadAsync(SignInSql.EndCodes, account);
                var signIns = await transaction.ReadAsync(SignInSql.EndSignIns, account);
                await transaction.RunAsync(
                    SignInSql.RecordPasskeyRemoved,
                    new SecurityEvent(
                        Guid.CreateVersion7(),
                        user,
                        $"passkey {passkey}: {passes.Count} passes removed, {codes.Count} codes and {signIns.Count} sign-ins ended"
                    )
                );
                return new SignInStep<PasskeyRemoval>.Done(
                    new PasskeyRemoval(
                        user,
                        Removed: true,
                        await PasskeysAsync(transaction, account),
                        await EventsAsync(transaction, user, most),
                        passes.Count,
                        codes.Count,
                        signIns.Count
                    )
                );
            },
            cancel
        );

    /// <summary>The account's passkeys, as its page lists them.</summary>
    private static async Task<IReadOnlyList<AccountPasskey>> PasskeysAsync(Transaction transaction, AccountId account) =>
        [
            .. (await transaction.ReadAsync(SignInSql.PasskeysOfAccount, account)).Select(row => new AccountPasskey(
                row.Id,
                row.Label,
                new DateTimeOffset(DateTime.SpecifyKind(row.CreatedAt, DateTimeKind.Utc)),
                row.LastUsedAt is { } used ? new DateTimeOffset(DateTime.SpecifyKind(used, DateTimeKind.Utc)) : null
            )),
        ];
}

/// <summary>A passkey of an account, as its page lists it: its id, the name its user gave it (none where none was given), when it was saved and when it was last used.</summary>
public sealed record AccountPasskey(Guid Id, string? Name, DateTimeOffset AddedAt, DateTimeOffset? LastUsedAt);

/// <summary>An account's passkeys, in the order of their places.</summary>
public sealed record AccountPasskeys(Guid Account, IReadOnlyList<AccountPasskey> Passkeys);

/// <summary>A ceremony opened to add a passkey to an account: its id and the options the page hands the browser.</summary>
public sealed record NewPasskeyOpening(Guid Account, Guid Ceremony, string OptionsJson);

/// <summary>A passkey added: its id, its place (1 to 10), and the account's passkeys with it.</summary>
public sealed record PasskeyAdded(Guid Account, Guid Passkey, int Place, IReadOnlyList<AccountPasskey> Passkeys);

/// <summary>
/// What came of a removal: removed, with what was ended with it, or not, because it was the
/// account's last passkey (nothing was changed); and the account's passkeys and newest events as
/// they are.
/// </summary>
public sealed record PasskeyRemoval(
    Guid Account,
    bool Removed,
    IReadOnlyList<AccountPasskey> Passkeys,
    IReadOnlyList<AccountEvent> Events,
    int PassesRemoved,
    int CodesEnded,
    int SignInsEnded
);
