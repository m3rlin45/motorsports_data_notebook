using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace InfernoCloud.Tests;

internal sealed class AbortedRequest : IStartupFilter
{
    public TaskCompletionSource Seen { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
        app =>
        {
            app.Use(
                async (context, rest) =>
                {
                    using var seen = context.RequestAborted.Register(() => Seen.TrySetResult());
                    try
                    {
                        await rest(context);
                    }
                    finally
                    {
                        if (context.RequestAborted.IsCancellationRequested)
                        {
                            Ended.TrySetResult();
                        }
                    }
                }
            );
            next(app);
        };
}
