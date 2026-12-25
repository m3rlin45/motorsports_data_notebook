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

    private static void MapDevices(RouteGroupBuilder api, SignInDatabase signIn, ILogger logger)
    {
        api.MapPost(
            ApproveDeviceRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                const string route = "uploader approve";
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.ApproveDeviceRequest, cancel) is not { } request ||
                    Secret.HashOf(request.Pass) is not { } pass ||
                    Secret.ThirtyTwoBytes(request.Code) is not { } hash ||
                    Base64Url.EncodeToString(hash) != request.Code ||
                    PasskeyNames.Kept(request.Name) is not { } name)
                {
                    return RefusedFor(logger, route, NotTheRoutes);
                }

                try
                {
                    return Answered(
                        await signIn.ApproveUploadDeviceAsync(pass, hash, name, cancel),
                        route, logger, _ => Results.Json(new DeviceChangedAnswer(true), SignInJson.Strict.DeviceChangedAnswer));
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        ).HasNoCommandYet(973, Accepts.Pass);

        api.MapPost(
            RevokeDeviceRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                const string route = "uploader revoke";
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.RevokeDeviceRequest, cancel) is not { } request ||
                    Secret.HashOf(request.Pass) is not { } pass || request.Id == Guid.Empty)
                {
                    return RefusedFor(logger, route, NotTheRoutes);
                }

                try
                {
                    return Answered(
                        await signIn.RevokeUploadDeviceAsync(pass, request.Id, cancel),
                        route, logger, _ => Results.Json(new DeviceChangedAnswer(true), SignInJson.Strict.DeviceChangedAnswer));
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        ).HasNoCommandYet(973, Accepts.Pass);

        api.MapPost(
            DeviceViewRoute,
            (HttpContext http, CancellationToken cancel) =>
                ReadViewAsync(
                    http, SignInJson.Strict.ViewRequest, "view uploaders", logger,
                    (_, view, binding) => signIn.ReadUploadDevicesAsync(view, binding, cancel),
                    devices => Results.Json(new DeviceViewAnswer([.. devices]), SignInJson.Strict.DeviceViewAnswer),
                    cancel)
        ).HasCommand(Accepts.Session);
    }
}

internal sealed record ApproveDeviceRequest(string Pass, string Code, string Name);
internal sealed record RevokeDeviceRequest(string Pass, Guid Id);
internal sealed record DeviceChangedAnswer(bool Done);
internal sealed record DeviceViewAnswer(UploadDevice[] Devices);

[JsonSerializable(typeof(ApproveDeviceRequest))]
[JsonSerializable(typeof(RevokeDeviceRequest))]
[JsonSerializable(typeof(DeviceChangedAnswer))]
[JsonSerializable(typeof(DeviceViewAnswer))]
internal sealed partial class SignInJson;
