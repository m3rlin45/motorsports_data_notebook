using System.Buffers.Text;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using InfernoCloud.Data;
using InfernoCloud.Service;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace InfernoCloud.SignIn;

/// <summary>
/// The passkey library (#434 B2): ASP.NET Core Identity's <see cref="PasskeyHandler{TUser}"/>,
/// called directly. It is built for each ceremony over a user manager whose store asks the
/// database only what <see cref="IPasskeyLookups"/> answers, inside the transaction of that
/// ceremony. No Entity Framework, no sign-in manager, no cookie, no service registration of
/// Identity's: the handler is given exactly what its constructor demands (a user manager and its
/// options), and the user manager exactly what it cannot do without (a store).
/// </summary>
/// <remarks>
/// Two settings are ours, and both come from <see cref="Deployment"/>, never from the request
/// (behind Hosting the request's <c>Host</c> is the service's own <c>run.app</c> address, and the
/// library's default origin check accepted whatever origin the request's own <c>Origin</c> header
/// repeated): the relying-party ID, and the one origin an answer may come from, matched exactly
/// and never across origins. User verification is required, the credential must be discoverable,
/// and attestation is not asked for.
/// <para>
/// The library turns every exception inside an answer's verification but a cancellation into a
/// refusal of the answer. What this code does inside it (the store, and the lookups behind it; the
/// origin check) is watched for each ceremony (<see cref="Faults"/>), and an exception of its is
/// thrown again once the library has answered: a fault of ours fails the request, never passes for
/// a passkey refused.
/// </para>
/// </remarks>
public sealed class Passkeys
{
    /// <summary>How long a ceremony can be answered: the browser's timeout, and the row's.</summary>
    public static readonly TimeSpan CeremonyLifetime = TimeSpan.FromMinutes(5);

    private readonly Deployment deployment;
    private readonly ILogger logger;

    public Passkeys(Deployment deployment, ILogger logger)
    {
        this.deployment = deployment;
        this.logger = logger;
    }

    /// <summary>The library for one ceremony, its origin check watched by the ceremony's <paramref name="faults"/>.</summary>
    private PasskeyHandler<PasskeyAccount> Handler(UserManager<PasskeyAccount> users, Faults faults) =>
        new(
            users,
            Options.Create(
                new IdentityPasskeyOptions
                {
                    ServerDomain = deployment.RelyingPartyId,
                    ValidateOrigin = context =>
                        faults.Watch(() =>
                            ValueTask.FromResult(
                                !context.CrossOrigin
                                    && context.TopOrigin is null
                                    && string.Equals(context.Origin, deployment.SignInOrigin, StringComparison.Ordinal)
                            )
                        ),
                    UserVerificationRequirement = "required",
                    ResidentKeyRequirement = "required",
                    AttestationConveyancePreference = "none",
                    AuthenticatorTimeout = CeremonyLifetime,
                }
            )
        );

    /// <summary>The options and the state of a registration for <paramref name="registrant"/>.</summary>
    public async Task<RegistrationCeremony> BeginRegistrationAsync(
        Registrant registrant,
        IPasskeyLookups lookups,
        HttpContext http,
        CancellationToken cancel
    )
    {
        var faults = new Faults();
        using var users = Users(lookups, faults, cancel);
        var made = await Handler(users, faults).MakeCreationOptionsAsync(
            // The user handle is the new account's id, as the library writes it: the UTF-8 of its text.
            new PasskeyUserEntity
            {
                Id = registrant.Account.ToString("D"),
                Name = registrant.Address,
                DisplayName = registrant.PersonName,
            },
            http
        );
        faults.ThrowIfAny();
        return new RegistrationCeremony(
            made.CreationOptionsJson,
            made.AttestationState ?? throw new InvalidOperationException("The passkey library made a registration with no state.")
        );
    }

    /// <summary>
    /// The options and the state of a registration for a recovery (#434, slice 5): a new passkey
    /// of an account that exists, its user handle the account's id as at enrolment. The library
    /// asks the store for the account's passkeys, to tell the browser not to make a second on an
    /// authenticator that holds one; the store answers none, since a recovery removes every one
    /// of them when it is finished, and the account's passkeys are not handed to whoever holds the
    /// link.
    /// </summary>
    public async Task<RegistrationCeremony> BeginRecoveryAsync(
        Registrant registrant,
        IPasskeyLookups lookups,
        HttpContext http,
        CancellationToken cancel
    )
    {
        var faults = new Faults();
        using var users = Users(lookups, faults, cancel, Excluded.None);
        var made = await Handler(users, faults).MakeCreationOptionsAsync(
            new PasskeyUserEntity
            {
                Id = registrant.Account.ToString("D"),
                Name = registrant.Address,
                DisplayName = registrant.PersonName,
            },
            http
        );
        faults.ThrowIfAny();
        return new RegistrationCeremony(
            made.CreationOptionsJson,
            made.AttestationState ?? throw new InvalidOperationException("The passkey library made a registration with no state.")
        );
    }

    /// <summary>
    /// The options and the state of a registration that adds a passkey to an account that has one
    /// (#434 B2), its user handle the account's id as at enrolment. The library asks the store for
    /// the account's passkeys, and the options name each as excluded, so that the browser does not
    /// make a second passkey on an authenticator that holds one of them.
    /// </summary>
    public async Task<RegistrationCeremony> BeginNewPasskeyAsync(
        Registrant registrant,
        IPasskeyLookups lookups,
        HttpContext http,
        CancellationToken cancel
    )
    {
        var faults = new Faults();
        using var users = Users(lookups, faults, cancel, Excluded.TheAccounts);
        var made = await Handler(users, faults).MakeCreationOptionsAsync(
            new PasskeyUserEntity
            {
                Id = registrant.Account.ToString("D"),
                Name = registrant.Address,
                DisplayName = registrant.PersonName,
            },
            http
        );
        faults.ThrowIfAny();
        return new RegistrationCeremony(
            made.CreationOptionsJson,
            made.AttestationState ?? throw new InvalidOperationException("The passkey library made a registration with no state.")
        );
    }

    /// <summary>
    /// The passkey of an answer to a registration, and the account it is for; null when the
    /// library refuses the answer or the user was not verified. Why it refused goes to the
    /// service's log, which stays in the project; the answer to the page says nothing of it.
    /// </summary>
    public async Task<VerifiedPasskey?> VerifyRegistrationAsync(
        string state,
        string credentialJson,
        IPasskeyLookups lookups,
        HttpContext http,
        CancellationToken cancel
    )
    {
        var faults = new Faults();
        using var users = Users(lookups, faults, cancel);
        var result = await Handler(users, faults).PerformAttestationAsync(
            new PasskeyAttestationContext
            {
                HttpContext = http,
                CredentialJson = credentialJson,
                AttestationState = state,
            }
        );
        faults.ThrowIfAny();
        if (!result.Succeeded)
        {
            logger.LogWarning("A registration was refused by the passkey library: {Reason}", result.Failure.Message);
            return null;
        }

        // Required in the options, and held here too: the handler is not trusted to have read it.
        if (!result.Passkey.IsUserVerified)
        {
            logger.LogWarning("A registration was refused: the authenticator did not verify the user.");
            return null;
        }

        if (!Guid.TryParseExact(result.UserEntity.Id, "D", out var account))
        {
            throw new InvalidOperationException("The passkey library answered a user handle that is not the account's id it was given.");
        }

        var passkey = result.Passkey;
        return new VerifiedPasskey(
            account,
            passkey.CredentialId,
            passkey.PublicKey,
            passkey.SignCount,
            passkey.IsBackupEligible,
            SaysTransports(credentialJson) ? passkey.Transports : null
        );
    }

    /// <summary>
    /// Whether an answer says its transports at all (a browser without <c>getTransports</c> does
    /// not, and a null says none). Where it does not, the library hands back an empty list, as if
    /// the browser had said there were none: its reader keeps the list's initial value since
    /// .NET 11, where .NET 10's gave null. The answer is read as the library reads it: a name in
    /// any case is the same name, and of a name given twice the last stands. The library has
    /// accepted the answer before this is asked, so it is JSON.
    /// </summary>
    private static bool SaysTransports(string credentialJson)
    {
        using var credential = JsonDocument.Parse(credentialJson);
        var said = false;
        if (Last(credential.RootElement, "response") is { ValueKind: JsonValueKind.Object } response)
        {
            said = Last(response, "transports") is { ValueKind: not JsonValueKind.Null };
        }

        return said;

        // The library's options are the web defaults: names ignore case, and of several the last stands.
        static JsonElement? Last(JsonElement element, string name)
        {
            JsonElement? last = null;
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    last = property.Value;
                }
            }

            return last;
        }
    }

    /// <summary>
    /// The options and the state of an assertion for a discoverable passkey: no account is named,
    /// so the options list no credential and the state names no user.
    /// </summary>
    public async Task<SignInCeremony> BeginSignInAsync(IPasskeyLookups lookups, HttpContext http, CancellationToken cancel)
    {
        var faults = new Faults();
        using var users = Users(lookups, faults, cancel);
        var made = await Handler(users, faults).MakeRequestOptionsAsync(null, http);
        faults.ThrowIfAny();
        return new SignInCeremony(
            made.RequestOptionsJson,
            made.AssertionState ?? throw new InvalidOperationException("The passkey library made an assertion with no state.")
        );
    }

    /// <summary>
    /// The passkey of an answer to an assertion, with its new counter, and the account it is of;
    /// null when the library refuses the answer or the user was not verified. Why it refused goes
    /// to the service's log; the answer to the page says nothing of it.
    /// </summary>
    /// <remarks>
    /// The library finds the account by the answer's user handle and the passkey by the account
    /// and the credential's id (<see cref="IPasskeyLookups.PasskeyOfAsync"/>); it verifies the
    /// origin, the relying party, the challenge, the user's presence and verification, the
    /// passkey's backup eligibility against the stored one, the signature by the stored key, and
    /// that the counter rises when either it or the stored one is not zero. The passkey it hands
    /// back is the one the store gave it with the new counter and backup state written in, so
    /// whether the user was verified is read here from the answer's own authenticator data.
    /// </remarks>
    public async Task<AssertedPasskey?> VerifySignInAsync(
        string state,
        string credentialJson,
        IPasskeyLookups lookups,
        HttpContext http,
        CancellationToken cancel
    )
    {
        var faults = new Faults();
        using var users = Users(lookups, faults, cancel);
        var result = await Handler(users, faults).PerformAssertionAsync(
            new PasskeyAssertionContext
            {
                HttpContext = http,
                CredentialJson = credentialJson,
                AssertionState = state,
            }
        );
        faults.ThrowIfAny();
        if (!result.Succeeded)
        {
            logger.LogWarning("A sign-in was refused by the passkey library: {Reason}", result.Failure.Message);
            return null;
        }

        // Required in the options, and held here too: the handler is not trusted to have read it.
        if (!UserVerified(credentialJson))
        {
            logger.LogWarning("A sign-in was refused: the authenticator did not verify the user.");
            return null;
        }

        return new AssertedPasskey(result.User.Id, result.Passkey.CredentialId, result.Passkey.SignCount);
    }

    /// <summary>The flags of an assertion's authenticator data (after the relying party's 32-byte hash): the user verified.</summary>
    private const byte UserVerifiedFlag = 0x04;

    /// <summary>
    /// Whether an answer's authenticator data says the user was verified. The answer is read
    /// again with no property twice, so that this reads the one authenticator data the library
    /// read; an answer it cannot read so is not one.
    /// </summary>
    private static bool UserVerified(string credentialJson)
    {
        JsonDocument credential;
        try
        {
            credential = JsonDocument.Parse(credentialJson, new JsonDocumentOptions { AllowDuplicateProperties = false });
        }
        catch (JsonException)
        {
            return false;
        }

        using (credential)
        {
            if (
                !credential.RootElement.TryGetProperty("response", out var response)
                || !response.TryGetProperty("authenticatorData", out var authenticatorData)
                || authenticatorData.ValueKind != JsonValueKind.String
                || authenticatorData.GetString() is not { } data
                || !Base64Url.IsValid(data)
            )
            {
                return false;
            }

            var bytes = Base64Url.DecodeFromChars(data);
            return bytes.Length > 32 && (bytes[32] & UserVerifiedFlag) != 0;
        }
    }

    /// <summary>
    /// The user manager the handler demands, given only the store: every other thing its
    /// constructor takes (options, a password hasher, validators, a key normaliser, an error
    /// describer, services) is left out, and the library's passkey calls use none of them (its
    /// methods the library calls check their arguments and ask the store, nothing else).
    /// </summary>
    /// <param name="excluded">What the store answers when the library asks for an account's passkeys.</param>
    private static UserManager<PasskeyAccount> Users(
        IPasskeyLookups lookups,
        Faults faults,
        CancellationToken cancel,
        Excluded excluded = Excluded.Refused
    ) => new CancellableUsers(new LookupStore(lookups, faults, excluded), cancel);

    /// <summary>
    /// A user manager whose calls to its store carry the request's cancellation. Its constructor
    /// is annotated as taking each argument, and takes null for every one but the store: the
    /// options are then its defaults, and with no services it looks up no token provider.
    /// </summary>
    private sealed class CancellableUsers(IUserStore<PasskeyAccount> store, CancellationToken cancel)
        : UserManager<PasskeyAccount>(store, null!, null!, null!, null!, null!, null!, null!, null!)
    {
        protected override CancellationToken CancellationToken => cancel;
    }
}

/// <summary>
/// What this code threw while the passkey library had it, in one ceremony: the store (its lookups,
/// the rows it hands over, its refusals of what it does not answer) and the origin check. The
/// library turns every exception inside an answer's verification but a cancellation into a refusal
/// of the answer, which would hide a fault of ours (the database's failure, a member nobody
/// expected it to call) as a passkey refused; so the first is kept here as it passes through, and
/// the caller throws it again once the library has answered.
/// </summary>
internal sealed class Faults
{
    private ExceptionDispatchInfo? first;

    /// <summary>Does the work, keeping its exception if it throws one.</summary>
    public async Task<T> Watch<T>(Func<Task<T>> work)
    {
        try
        {
            return await work();
        }
        catch (Exception failed)
        {
            first ??= ExceptionDispatchInfo.Capture(failed);
            throw;
        }
    }

    /// <inheritdoc cref="Watch{T}(Func{Task{T}})"/>
    public T Watch<T>(Func<T> work)
    {
        try
        {
            return work();
        }
        catch (Exception failed)
        {
            first ??= ExceptionDispatchInfo.Capture(failed);
            throw;
        }
    }

    /// <summary>Throws the first exception kept, where the library kept it from its caller.</summary>
    public void ThrowIfAny() => first?.Throw();
}

/// <summary>An account, as the passkey library is told of it: its id and nothing else.</summary>
internal sealed class PasskeyAccount(Guid id)
{
    public Guid Id { get; } = id;
}

/// <summary>
/// The store the user manager is given: what the passkey library asks of the database for an
/// enrolment, a recovery, a passkey added and a sign-in, answered by <see cref="IPasskeyLookups"/>, and nothing
/// else. Every member the library does not call for those refuses, so that a call nobody expected
/// fails loudly.
/// </summary>
/// <param name="excluded">What the store answers when the library asks for an account's passkeys, which it does to exclude them from a registration's options.</param>
internal sealed class LookupStore(IPasskeyLookups lookups, Faults faults, Excluded excluded = Excluded.Refused) : IUserPasskeyStore<PasskeyAccount>
{
    /// <summary>
    /// A passkey of the account, as the library reads it at an assertion: of the row, the public
    /// key, the counter and the backup eligibility (the id and when it was saved are handed back
    /// as they are). The rest is not read at an assertion: the transports are left out;
    /// verification is true because a passkey is saved only with the user verified; the backup
    /// state is not kept, starts false, and the library writes the answer's into what it hands
    /// back; the attestation object and the client data of the registration are not kept and are
    /// empty.
    /// </summary>
    public Task<UserPasskeyInfo?> FindPasskeyAsync(PasskeyAccount user, byte[] credentialId, CancellationToken cancellationToken) =>
        faults.Watch(async () =>
            await lookups.PasskeyOfAsync(user.Id, credentialId) is { } stored
                ? new UserPasskeyInfo(
                credentialId,
                stored.PublicKey,
                new DateTimeOffset(stored.CreatedAt, TimeSpan.Zero),
                checked((uint)stored.SignCount),
                transports: null,
                isUserVerified: true,
                stored.IsBackupEligible,
                isBackedUp: false,
                attestationObject: [],
                clientDataJson: []
            )
            : null
        );

    public Task<string> GetUserIdAsync(PasskeyAccount user, CancellationToken cancellationToken) =>
        faults.Watch(() => Task.FromResult(user.Id.ToString("D")));

    public Task<PasskeyAccount?> FindByIdAsync(string userId, CancellationToken cancellationToken) =>
        faults.Watch(async () =>
            Guid.TryParseExact(userId, "D", out var id) && await lookups.AccountExistsAsync(id) ? new PasskeyAccount(id) : null
        );

    public Task<PasskeyAccount?> FindByPasskeyIdAsync(byte[] credentialId, CancellationToken cancellationToken) =>
        faults.Watch(async () => await lookups.AccountOfCredentialAsync(credentialId) is { } id ? new PasskeyAccount(id) : null);

    public Task<string?> GetUserNameAsync(PasskeyAccount user, CancellationToken cancellationToken) => Refused<string?>();

    public Task SetUserNameAsync(PasskeyAccount user, string? userName, CancellationToken cancellationToken) => Refused<bool>();

    public Task<string?> GetNormalizedUserNameAsync(PasskeyAccount user, CancellationToken cancellationToken) =>
        Refused<string?>();

    public Task SetNormalizedUserNameAsync(PasskeyAccount user, string? normalizedName, CancellationToken cancellationToken) =>
        Refused<bool>();

    public Task<IdentityResult> CreateAsync(PasskeyAccount user, CancellationToken cancellationToken) => Refused<IdentityResult>();

    public Task<IdentityResult> UpdateAsync(PasskeyAccount user, CancellationToken cancellationToken) => Refused<IdentityResult>();

    public Task<IdentityResult> DeleteAsync(PasskeyAccount user, CancellationToken cancellationToken) => Refused<IdentityResult>();

    public Task<PasskeyAccount?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) =>
        Refused<PasskeyAccount?>();

    public Task AddOrUpdatePasskeyAsync(PasskeyAccount user, UserPasskeyInfo passkey, CancellationToken cancellationToken) =>
        Refused<bool>();

    /// <summary>
    /// The account's passkeys, as a registration's options exclude them: of each, its credential's
    /// id is what the library reads, and the rest is handed over as <see cref="FindPasskeyAsync"/>
    /// hands it, the transports left out.
    /// </summary>
    public Task<IList<UserPasskeyInfo>> GetPasskeysAsync(PasskeyAccount user, CancellationToken cancellationToken) =>
        excluded switch
        {
            Excluded.None => faults.Watch(() => Task.FromResult<IList<UserPasskeyInfo>>([])),
            Excluded.TheAccounts => faults.Watch(async () =>
                (IList<UserPasskeyInfo>)
                    [
                        .. (await lookups.PasskeysOfAsync(user.Id)).Select(kept => new UserPasskeyInfo(
                            kept.CredentialId,
                            kept.PublicKey,
                            new DateTimeOffset(kept.CreatedAt, TimeSpan.Zero),
                            checked((uint)kept.SignCount),
                            transports: null,
                            isUserVerified: true,
                            kept.IsBackupEligible,
                            isBackedUp: false,
                            attestationObject: [],
                            clientDataJson: []
                        )),
                    ]
            ),
            _ => Refused<IList<UserPasskeyInfo>>(),
        };

    public Task RemovePasskeyAsync(PasskeyAccount user, byte[] credentialId, CancellationToken cancellationToken) =>
        Refused<bool>();

    public void Dispose() { }

    private Task<T> Refused<T>([System.Runtime.CompilerServices.CallerMemberName] string member = "")
    {
        Func<Task<T>> refusal = () =>
            throw new NotSupportedException($"The passkey library asked the store for {member}, which neither enrolment, a recovery, a passkey added nor sign-in answers.");
        return faults.Watch(refusal);
    }
}

/// <summary>What the store answers when the passkey library asks for an account's passkeys.</summary>
internal enum Excluded
{
    /// <summary>It refuses: neither an enrolment, whose account is new, nor an answer asks.</summary>
    Refused,

    /// <summary>None: a recovery's registration, where every one is removed when the recovery is finished, and none is handed to whoever holds the link.</summary>
    None,

    /// <summary>The account's own: a passkey added to an account that has one, which must not be made again on an authenticator that holds one of them.</summary>
    TheAccounts,
}
