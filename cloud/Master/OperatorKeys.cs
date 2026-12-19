using System.Buffers.Text;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using InfernoCloud.Data;
using InfernoCloud.Service;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace InfernoCloud.Master;

/// <summary>
/// The master tool's security keys (#434 B9; slice 8, piece B2; #433, ruling 112): ASP.NET Core
/// Identity's <see cref="PasskeyHandler{TUser}"/>, called directly over a store that asks the
/// database only what <see cref="IPasskeyLookups"/> answers, as the sign-in service's
/// <c>Passkeys</c> does for users' passkeys. It is the master tool's own, on its own relying-party
/// ID, and shares nothing with the sign-in service's but the library.
/// </summary>
/// <remarks>
/// <para>
/// The relying-party ID and the one origin an answer may come from are the master tool's, from
/// <see cref="Deployment"/>, never from the request: matched exactly, never across origins and
/// never in a frame. User verification is required (the key's PIN), the credential must be
/// discoverable, so that signing in names nobody, and attestation is not asked for.
/// </para>
/// <para>
/// A key whose credential may be copied to another device (backup eligible: a synced passkey) is
/// refused: the operator's keys are physical ones (ruling 112). Without attestation nothing proves
/// that a key is a physical one; a key that keeps its credential to itself, as a platform
/// authenticator also may, is what can be held to.
/// </para>
/// <para>
/// The library turns every exception inside an answer's verification but a cancellation into a
/// refusal of the answer; what this code does inside it is watched (<see cref="Faults"/>), and an
/// exception of its is thrown again once the library has answered.
/// </para>
/// </remarks>
public sealed class OperatorKeys(Deployment deployment, ILogger logger)
{
    /// <summary>How long a ceremony can be answered: the browser's timeout, and the row's (0011).</summary>
    public static readonly TimeSpan CeremonyLifetime = MasterDatabase.CeremonyLifetime;

    private PasskeyHandler<OperatorAccount> Handler(UserManager<OperatorAccount> users, Faults faults) =>
        new(
            users,
            Options.Create(
                new IdentityPasskeyOptions
                {
                    ServerDomain = deployment.MasterRelyingPartyId,
                    ValidateOrigin = context =>
                        faults.Watch(() =>
                            ValueTask.FromResult(
                                !context.CrossOrigin
                                    && context.TopOrigin is null
                                    && string.Equals(context.Origin, deployment.MasterOrigin, StringComparison.Ordinal)
                            )
                        ),
                    UserVerificationRequirement = "required",
                    ResidentKeyRequirement = "required",
                    AttestationConveyancePreference = "none",
                    AuthenticatorTimeout = CeremonyLifetime,
                }
            )
        );

    /// <summary>
    /// The options and the state of a registration of a key for the operator: the user handle is the
    /// operator account's id; the operator's keys, if any, are listed for the browser not to make a
    /// second credential on a key that holds one.
    /// </summary>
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
    /// The key of an answer to a registration, and the account it is for; null when the library
    /// refuses the answer, the user was not verified, or the credential may be copied to another
    /// device. Why goes to the service's log; the answer to the page says nothing of it.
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
            logger.LogWarning("A key's registration was refused by the passkey library: {Reason}", result.Failure.Message);
            return null;
        }

        // Required in the options, and held here too: the handler is not trusted to have read it.
        if (!result.Passkey.IsUserVerified)
        {
            logger.LogWarning("A key's registration was refused: the authenticator did not verify the user.");
            return null;
        }

        if (result.Passkey.IsBackupEligible)
        {
            logger.LogWarning("A key's registration was refused: its credential may be copied to another device, so it is no hardware key.");
            return null;
        }

        if (!Guid.TryParseExact(result.UserEntity.Id, "D", out var account))
        {
            throw new InvalidOperationException("The passkey library answered a user handle that is not the account's id it was given.");
        }

        var passkey = result.Passkey;
        return new VerifiedPasskey(account, passkey.CredentialId, passkey.PublicKey, passkey.SignCount, passkey.IsBackupEligible, passkey.Transports);
    }

    /// <summary>The options and the state of an assertion for a discoverable key: no account is named.</summary>
    public Task<SignInCeremony> BeginSignInAsync(IPasskeyLookups lookups, HttpContext http, CancellationToken cancel) =>
        BeginAssertionAsync(null, lookups, http, cancel);

    /// <summary>The options and the state of an assertion by one of the operator's keys, which the options list: a new key's approval.</summary>
    public Task<SignInCeremony> BeginApprovalAsync(Guid account, IPasskeyLookups lookups, HttpContext http, CancellationToken cancel) =>
        BeginAssertionAsync(new OperatorAccount(account), lookups, http, cancel);

    private async Task<SignInCeremony> BeginAssertionAsync(OperatorAccount? account, IPasskeyLookups lookups, HttpContext http, CancellationToken cancel)
    {
        var faults = new Faults();
        using var users = Users(lookups, faults, cancel);
        var made = await Handler(users, faults).MakeRequestOptionsAsync(account, http);
        faults.ThrowIfAny();
        return new SignInCeremony(
            made.RequestOptionsJson,
            made.AssertionState ?? throw new InvalidOperationException("The passkey library made an assertion with no state.")
        );
    }

    /// <summary>
    /// The key of an answer to an assertion, with its new counter, and the account it is of; null
    /// when the library refuses the answer or the user was not verified.
    /// </summary>
    public async Task<AssertedPasskey?> VerifyAssertionAsync(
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
            logger.LogWarning("A key's assertion was refused by the passkey library: {Reason}", result.Failure.Message);
            return null;
        }

        if (!UserVerified(credentialJson))
        {
            logger.LogWarning("A key's assertion was refused: the authenticator did not verify the user.");
            return null;
        }

        return new AssertedPasskey(result.User.Id, result.Passkey.CredentialId, result.Passkey.SignCount);
    }

    /// <summary>The flags of an assertion's authenticator data (after the relying party's 32-byte hash): the user verified.</summary>
    private const byte UserVerifiedFlag = 0x04;

    /// <summary>
    /// Whether an answer's authenticator data says the user was verified, read again with no
    /// property twice, so that this reads the one authenticator data the library read.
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

    private static UserManager<OperatorAccount> Users(IPasskeyLookups lookups, Faults faults, CancellationToken cancel) =>
        new CancellableUsers(new OperatorKeyStore(lookups, faults), cancel);

    /// <summary>A user manager whose calls to its store carry the request's cancellation (as the sign-in service's).</summary>
    private sealed class CancellableUsers(IUserStore<OperatorAccount> store, CancellationToken cancel)
        : UserManager<OperatorAccount>(store, null!, null!, null!, null!, null!, null!, null!, null!)
    {
        protected override CancellationToken CancellationToken => cancel;
    }
}

/// <summary>What this code threw while the passkey library had it, in one ceremony (as the sign-in service's).</summary>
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

/// <summary>An operator account, as the passkey library is told of it: its id and nothing else.</summary>
internal sealed class OperatorAccount(Guid id)
{
    public Guid Id { get; } = id;
}

/// <summary>
/// The store the user manager is given: what the passkey library asks of the database for an
/// enrolment, a new key's approval and registration, and a sign-in, answered by
/// <see cref="IPasskeyLookups"/>, and nothing else. Every member the library does not call for
/// those refuses, so that a call nobody expected fails loudly.
/// </summary>
internal sealed class OperatorKeyStore(IPasskeyLookups lookups, Faults faults) : IUserPasskeyStore<OperatorAccount>
{
    public Task<UserPasskeyInfo?> FindPasskeyAsync(OperatorAccount user, byte[] credentialId, CancellationToken cancellationToken) =>
        faults.Watch(async () =>
            await lookups.PasskeyOfAsync(user.Id, credentialId) is { } stored
                ? Info(credentialId, stored.PublicKey, stored.SignCount, stored.IsBackupEligible, null, stored.CreatedAt)
                : null
        );

    /// <summary>The operator's keys: listed in an assertion's options to ask for one of them, and in a registration's to keep one from being added twice.</summary>
    public Task<IList<UserPasskeyInfo>> GetPasskeysAsync(OperatorAccount user, CancellationToken cancellationToken) =>
        faults.Watch(async () =>
            (IList<UserPasskeyInfo>)
                [
                    .. (await lookups.PasskeysOfAsync(user.Id)).Select(key =>
                        Info(
                            key.CredentialId,
                            key.PublicKey,
                            key.SignCount,
                            key.IsBackupEligible,
                            null,
                            key.CreatedAt
                        )
                    ),
                ]
        );

    public Task<string> GetUserIdAsync(OperatorAccount user, CancellationToken cancellationToken) =>
        faults.Watch(() => Task.FromResult(user.Id.ToString("D")));

    public Task<OperatorAccount?> FindByIdAsync(string userId, CancellationToken cancellationToken) =>
        faults.Watch(async () =>
            Guid.TryParseExact(userId, "D", out var id) && await lookups.AccountExistsAsync(id) ? new OperatorAccount(id) : null
        );

    public Task<OperatorAccount?> FindByPasskeyIdAsync(byte[] credentialId, CancellationToken cancellationToken) =>
        faults.Watch(async () => await lookups.AccountOfCredentialAsync(credentialId) is { } id ? new OperatorAccount(id) : null);

    public Task<string?> GetUserNameAsync(OperatorAccount user, CancellationToken cancellationToken) => Refused<string?>();

    public Task SetUserNameAsync(OperatorAccount user, string? userName, CancellationToken cancellationToken) => Refused<bool>();

    public Task<string?> GetNormalizedUserNameAsync(OperatorAccount user, CancellationToken cancellationToken) => Refused<string?>();

    public Task SetNormalizedUserNameAsync(OperatorAccount user, string? normalizedName, CancellationToken cancellationToken) =>
        Refused<bool>();

    public Task<IdentityResult> CreateAsync(OperatorAccount user, CancellationToken cancellationToken) => Refused<IdentityResult>();

    public Task<IdentityResult> UpdateAsync(OperatorAccount user, CancellationToken cancellationToken) => Refused<IdentityResult>();

    public Task<IdentityResult> DeleteAsync(OperatorAccount user, CancellationToken cancellationToken) => Refused<IdentityResult>();

    public Task<OperatorAccount?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) => Refused<OperatorAccount?>();

    public Task AddOrUpdatePasskeyAsync(OperatorAccount user, UserPasskeyInfo passkey, CancellationToken cancellationToken) => Refused<bool>();

    public Task RemovePasskeyAsync(OperatorAccount user, byte[] credentialId, CancellationToken cancellationToken) => Refused<bool>();

    public void Dispose() { }

    /// <summary>
    /// A key as the library reads it: verification is true because a key is saved only with the user
    /// verified; the backup state is not kept, starts false, and the library writes the answer's into
    /// what it hands back; the registration's attestation and client data are not kept.
    /// </summary>
    private static UserPasskeyInfo Info(byte[] credentialId, byte[] publicKey, long signCount, bool backupEligible, string[]? transports, DateTime createdAt) =>
        new(
            credentialId,
            publicKey,
            new DateTimeOffset(createdAt, TimeSpan.Zero),
            checked((uint)signCount),
            transports,
            isUserVerified: true,
            backupEligible,
            isBackedUp: false,
            attestationObject: [],
            clientDataJson: []
        );

    private Task<T> Refused<T>([System.Runtime.CompilerServices.CallerMemberName] string member = "")
    {
        Func<Task<T>> refusal = () =>
            throw new NotSupportedException($"The passkey library asked the operator's key store for {member}, which no ceremony of the master tool answers.");
        return faults.Watch(refusal);
    }
}
