using Microsoft.Extensions.Logging;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>Collects what the driver logs for each executed command of one data source, so a test can count the statements of an open.</summary>
internal sealed class CommandLog : ILoggerFactory
{
    private readonly List<string> _commands = [];

    /// <summary>The logged commands since the last <see cref="Clear"/>, in order.</summary>
    public IReadOnlyList<string> Commands
    {
        get
        {
            lock (_commands)
                return [.. _commands];
        }
    }

    public void Clear()
    {
        lock (_commands)
            _commands.Clear();
    }

    public ILogger CreateLogger(string categoryName) => new Logger(categoryName == "Npgsql.Command" ? _commands : null);

    public void AddProvider(ILoggerProvider provider)
    {
    }

    public void Dispose()
    {
    }

    private sealed class Logger(List<string>? commands) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => commands is not null && logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (commands is null || logLevel < LogLevel.Information)
                return;
            lock (commands)
                commands.Add(formatter(state, exception));
        }
    }
}
