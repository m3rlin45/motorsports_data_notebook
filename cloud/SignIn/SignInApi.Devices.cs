using System.Buffers.Text;
using System.Text.Json.Serialization;
using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

public static partial class SignInApi
{
    private const string ApproveDeviceRoute = "/members/device/approve";
    private const string RevokeDeviceRoute = "/members/device/revoke";
    private const string DeviceViewRoute = "/view/devices";

    public const string ApproveDevicePath = ApiRoutes.PagesPrefix + ApproveDeviceRoute;
    public const string RevokeDevicePath = ApiRoutes.PagesPrefix + RevokeDeviceRoute;
    public const string DeviceViewPath = ApiRoutes.PagesPrefix + DeviceViewRoute;

    private static void MapDevices(RouteGroupBuilder api, PassRoutes withPass, SignInDatabase signIn, ILogger logger)
    {
        withPass.Map(
            Permissions.DeviceApprove, ApproveDeviceRoute, "uploader approve", SignInJson.Strict.ApproveDeviceRequest,
            async (call, request, pass, cancel) =>
                Secret.ThirtyTwoBytes(request.Code) is not { } hash ||
                Base64Url.EncodeToString(hash) != request.Code ||
                PasskeyNames.Kept(request.Name) is not { } name
                    ? call.Refused(NotTheRoutes)
                    : call.Answered(
                        await signIn.ApproveUploadDeviceAsync(call.Asks, pass, hash, name, cancel),
                        _ => Results.Json(new DeviceChangedAnswer(true), SignInJson.Strict.DeviceChangedAnswer)),
            badPass: NotTheRoutes
        );

        MapEndById(withPass, Permissions.DeviceRevoke, RevokeDeviceRoute, "uploader revoke", signIn.RevokeUploadDeviceAsync);

        api.MapPost(
            DeviceViewRoute,
            (HttpContext http, CancellationToken cancel) =>
                ReadViewAsync(
                    http, SignInJson.Strict.ViewRequest, "view uploaders", logger,
                    (_, view, binding) => signIn.ReadUploadDevicesAsync(ApiRoutes.PermissionOf(http), view, binding, cancel, ApiRoutes.ClientHash(http.Request)),
                    devices => Results.Json(new DeviceViewAnswer([.. devices]), SignInJson.Strict.DeviceViewAnswer),
                    cancel)
        ).WithMetadata(Permissions.ViewDevices);
    }

    private static void MapEndById(PassRoutes withPass, Permission permission, string route, string step, Func<Permission, byte[], Guid, CancellationToken, Task<SignInStep<Guid>>> end) =>
        withPass.Map(
            permission, route, step, SignInJson.Strict.EndByIdRequest,
            async (call, request, pass, cancel) =>
                request.Id == Guid.Empty
                    ? call.Refused(NotTheRoutes)
                    : call.Answered(await end(call.Asks, pass, request.Id, cancel), _ => Results.Json(new DeviceChangedAnswer(true), SignInJson.Strict.DeviceChangedAnswer)),
            badPass: NotTheRoutes
        );
}

internal sealed record ApproveDeviceRequest(string Pass, string Code, string Name) : IWithPass;
internal sealed record EndByIdRequest(string Pass, Guid Id) : IWithPass;
internal sealed record DeviceChangedAnswer(bool Done);
internal sealed record DeviceViewAnswer(UploadDevice[] Devices);

[JsonSerializable(typeof(ApproveDeviceRequest))]
[JsonSerializable(typeof(EndByIdRequest))]
[JsonSerializable(typeof(DeviceChangedAnswer))]
[JsonSerializable(typeof(DeviceViewAnswer))]
internal sealed partial class SignInJson;
