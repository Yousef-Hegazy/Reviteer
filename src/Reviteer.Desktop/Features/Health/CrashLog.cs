using System.Runtime.InteropServices;

namespace Reviteer.Desktop.Features.Health;

/// <summary>Redacted crash log under %LocalAppData%\Reviteer\logs plus a best-effort recovery dialog.</summary>
public sealed class CrashLog(string directory)
{
    private readonly object gate = new();

    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Reviteer", "logs");

    public string LogDirectory { get; } = directory;

    public string? Write(string source, Exception? exception)
    {
        try
        {
            lock (gate)
            {
                Directory.CreateDirectory(LogDirectory);
                var path = Path.Combine(LogDirectory, $"crash-{DateTime.UtcNow:yyyyMMdd}.log");
                var entry = $"{DateTime.UtcNow:O} [{source}] {exception?.GetType().FullName}: {HostRedactor.Redact(exception?.ToString())}{Environment.NewLine}";
                File.AppendAllText(path, entry);
                return path;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // Logging must never itself crash the host.
        }
    }

    public static void ShowRecoveryDialog(string? logPath)
    {
        var where = logPath is null ? string.Empty : $"\n\nDetails were saved to:\n{logPath}";
        try
        {
            _ = MessageBoxW(IntPtr.Zero,
                "Reviteer ran into an unexpected problem and needs to close. Reopen the app to continue; your drawings are not modified." + where,
                "Reviteer", 0x10);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Non-Windows host: nothing to show.
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
