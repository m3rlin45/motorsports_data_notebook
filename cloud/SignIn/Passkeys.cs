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
    public static readonly TimeSpan CeremonyLifetime = TimeSpan.FromMinutes(5);

    private readonly Deployment deployment;
    private readonly ILogger logger;

    public Passkeys(Deployment deployment, ILogger logger)
    {
        this.deployment = deployment;
        this.logger = logger;
    }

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

    private static bool SaysTransports(string credentialJson)
    {
        using var credential = JsonDocument.Parse(credentialJson);
        var said = false;
        if (Last(credential.RootElement, "response") is { ValueKind: JsonValueKind.Object } response)
        {
            said = Last(response, "transports") is { ValueKind: not JsonValueKind.Null };
        }

        return said;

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

        if (!UserVerified(credentialJson))
        {
            logger.LogWarning("A sign-in was refused: the authenticator did not verify the user.");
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

    private static UserManager<PasskeyAccount> Users(
        IPasskeyLookups lookups,
        Faults faults,
        CancellationToken cancel,
        Excluded excluded = Excluded.Refused
    ) => new CancellableUsers(new LookupStore(lookups, faults, excluded), cancel);

    // A user manager whose calls to its store carry the request's cancellation. Its constructor is annotated as
    // taking each argument, and takes null for every one but the store: the options are then its defaults, and
    // with no services it looks up no token provider.
    private sealed class CancellableUsers(IUserStore<PasskeyAccount> store, CancellationToken cancel)
        : UserManager<PasskeyAccount>(store, null!, null!, null!, null!, null!, null!, null!, null!)
    {
        protected override CancellationToken CancellationToken => cancel;
    }
}

// What this code threw while the passkey library had it, in one ceremony: the store (its lookups, the rows it
// hands over, its refusals of what it does not answer) and the origin check. The library turns every exception
// inside an answer's verification but a cancellation into a refusal of the answer, which would hide a fault of
// ours (the database's failure, a member nobody expected it to call) as a passkey refused; so the first is kept
// here as it passes through, and the caller throws it again once the library has answered.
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

internal sealed class PasskeyAccount(Guid id)
{
    public Guid Id { get; } = id;
}

internal sealed class LookupStore(IPasskeyLookups lookups, Faults faults, Excluded excluded = Excluded.Refused) : IUserPasskeyStore<PasskeyAccount>
{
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

internal enum Excluded
{
    Refused,

    None,

    TheAccounts,
}
