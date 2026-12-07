using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Frelis.SPO.Tests.Hosting;

/// <summary>A logger provider that keeps every written line, and counts how often a line was formatted.</summary>
internal sealed class LogCapture(LogLevel minimum = LogLevel.Trace) : ILoggerProvider
{
    internal sealed record Line(string Category, LogLevel Level, EventId Id, string Text);

    private readonly LogLevel minimum = minimum;
    private int formatted;

    public ConcurrentQueue<Line> Lines { get; } = new();

    public int Formatted => Volatile.Read(ref formatted);

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose()
    {
    }

    private sealed class Logger(LogCapture owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && logLevel >= owner.minimum;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
                return;
            Interlocked.Increment(ref owner.formatted);
            owner.Lines.Enqueue(new Line(category, logLevel, eventId, formatter(state, exception)));
        }
    }
}
