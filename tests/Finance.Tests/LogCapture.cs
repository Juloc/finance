using Microsoft.Extensions.Logging;

namespace Finance.Tests;

/// <summary>Collects every line the app logs (message and exception text), at every level, so a test can look for what must never be in a log.</summary>
public sealed class LogCapture : ILoggerProvider
{
    private readonly List<string> _lines = [];

    public string[] Lines { get { lock (_lines) return [.. _lines]; } }

    public ILogger CreateLogger(string category) => new Capture(this, category);

    public void Dispose() { }

    private sealed class Capture(LogCapture owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (owner._lines) owner._lines.Add($"{category}: {formatter(state, exception)} {exception}");
        }
    }
}
