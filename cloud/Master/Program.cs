using InfernoCloud.Service;

namespace InfernoCloud.Master;

/// <summary>
/// The master tool (#434 B9; slice 8, piece B1): the operator's service, a Cloud Run service of the
/// one image behind Identity-Aware Proxy on its own run.app address (infra/modules/platform/master.tf),
/// which only a Google identity granted access reaches. Today it is its shell: the pipeline's two
/// routes and its own page (<see cref="MasterPages"/>), which it serves itself in every build, since
/// it has no Hosting site. It has no database yet, and is told its environment and nothing else.
/// </summary>
public sealed class MasterService
{
    private MasterService() { }

    /// <summary>The entry point, in a named class so that the tests can host the service in-process.</summary>
    public static void Main(string[] args)
    {
        var app = ServiceApp.CreateBuilder(args).Build();
        app.MapPipelineRoutes("master");
        app.MapMasterPages();
        app.Run();
    }
}
