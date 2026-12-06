using Microsoft.Extensions.Logging;

namespace Reviteer.RevitBridge.Features.NamedPipeServer;

/// <summary>Minimal append-only file logger writing to %LOCALAPPDATA%\Reviteer\logs (never throws).</summary>
public sealed class BridgeFileLoggerProvider(string logDirectory) : ILoggerProvider
{
    private readonly object _gate = new();

    public static string DefaultLogDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Reviteer", "logs");

    public string LogDirectory { get; } = logDirectory;

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose()
    {
    }

    /// <summary>Appends one line to today's bridge log; failures are swallowed.</summary>
    public void Write(string line)
    {
        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(LogDirectory);
                File.AppendAllText(
                    Path.Combine(LogDirectory, $"revit-bridge-{DateTime.UtcNow:yyyyMMdd}.log"),
                    line + Environment.NewLine);
            }
        }
        catch (Exception)
        {
            // Logging must never take Revit down.
        }
    }

    private sealed class FileLogger(BridgeFileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var line = $"{DateTime.UtcNow:O} [{logLevel}] {category}: {formatter(state, exception)}";
            provider.Write(exception is null ? line : $"{line}{Environment.NewLine}{exception}");
        }
    }
}
