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
            ApproveDeviceRoute, "uploader approve", SignInJson.Strict.ApproveDeviceRequest,
            async (call, request, pass, cancel) =>
                Secret.ThirtyTwoBytes(request.Code) is not { } hash ||
                Base64Url.EncodeToString(hash) != request.Code ||
                PasskeyNames.Kept(request.Name) is not { } name
                    ? call.Refused(NotTheRoutes)
                    : call.Answered(
                        await signIn.ApproveUploadDeviceAsync(pass, hash, name, cancel),
                        _ => Results.Json(new DeviceChangedAnswer(true), SignInJson.Strict.DeviceChangedAnswer)),
            badPass: NotTheRoutes
        ).HasNoCommandYet(973);

        MapEndById(withPass, RevokeDeviceRoute, "uploader revoke", signIn.RevokeUploadDeviceAsync).HasNoCommandYet(973);

        api.MapPost(
            DeviceViewRoute,
            (HttpContext http, CancellationToken cancel) =>
                ReadViewAsync(
                    http, SignInJson.Strict.ViewRequest, "view uploaders", logger,
                    (_, view, binding) => signIn.ReadUploadDevicesAsync(view, binding, cancel, ApiRoutes.ClientHash(http.Request)),
                    devices => Results.Json(new DeviceViewAnswer([.. devices]), SignInJson.Strict.DeviceViewAnswer),
                    cancel)
        ).HasCommand(Accepts.Session);
    }

    private static PassRoute MapEndById(PassRoutes withPass, string route, string step, Func<byte[], Guid, CancellationToken, Task<SignInStep<Guid>>> end) =>
        withPass.Map(
            route, step, SignInJson.Strict.EndByIdRequest,
            async (call, request, pass, cancel) =>
                request.Id == Guid.Empty
                    ? call.Refused(NotTheRoutes)
                    : call.Answered(await end(pass, request.Id, cancel), _ => Results.Json(new DeviceChangedAnswer(true), SignInJson.Strict.DeviceChangedAnswer)),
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
