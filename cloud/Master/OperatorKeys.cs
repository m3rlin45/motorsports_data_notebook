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

    public Task<SignInCeremony> BeginSignInAsync(IPasskeyLookups lookups, HttpContext http, CancellationToken cancel) =>
        BeginAssertionAsync(null, lookups, http, cancel);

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

    private const byte UserVerifiedFlag = 0x04;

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

internal sealed class Faults
{
    private ExceptionDispatchInfo? first;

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

    public void ThrowIfAny() => first?.Throw();
}

internal sealed class OperatorAccount(Guid id)
{
    public Guid Id { get; } = id;
}

internal sealed class OperatorKeyStore(IPasskeyLookups lookups, Faults faults) : IUserPasskeyStore<OperatorAccount>
{
    public Task<UserPasskeyInfo?> FindPasskeyAsync(OperatorAccount user, byte[] credentialId, CancellationToken cancellationToken) =>
        faults.Watch(async () =>
            await lookups.PasskeyOfAsync(user.Id, credentialId) is { } stored
                ? Info(credentialId, stored.PublicKey, stored.SignCount, stored.IsBackupEligible, null, stored.CreatedAt)
                : null
        );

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
