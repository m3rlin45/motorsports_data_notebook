using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace InfernoCloud.Tests;

/// <summary>
/// A look into a hosted service at the one request of a test whose asker goes away: when the
/// abort reached the service, and when the service let the request go. Given to a
/// <see cref="SignInSite"/> as a startup filter, it is the first thing every request passes
/// through, so the service's own callbacks on the abort, made later, run before it is seen (a
/// token runs its newest first), and the request is let go once the service's work on it is done.
/// </summary>
internal sealed class AbortedRequest : IStartupFilter
{
    /// <summary>Set when the abort reached the service.</summary>
    public TaskCompletionSource Seen { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Set when the service let the aborted request go: its route has returned.</summary>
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
