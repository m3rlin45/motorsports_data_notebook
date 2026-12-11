using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace InfernoCloud.Tests;

/// <summary>
/// Every line a hosted service logs, of every category (the framework's and the HTTP client's
/// included) and every level, with the text of an exception: what a search for a secret in the
/// log reads. A host it is given to logs from <see cref="LogLevel.Trace"/> up (<see cref="Add"/>).
/// </summary>
internal sealed class EveryLogLine : ILoggerProvider
{
    private readonly ConcurrentQueue<(string Category, string Message)> lines = new();

    public IReadOnlyList<(string Category, string Message)> Lines => [.. lines];

    /// <summary>The provider, and every level, for a host's services.</summary>
    public void Add(IServiceCollection services) => services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(this));

    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, lines);

    public void Dispose() { }

    private sealed class Logger(string category, ConcurrentQueue<(string, string)> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Enqueue((category, exception is null ? formatter(state, null) : $"{formatter(state, exception)} {exception}"));
    }
}
