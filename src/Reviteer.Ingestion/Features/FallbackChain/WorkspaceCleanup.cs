namespace Reviteer.Ingestion.Features.FallbackChain;

/// <summary>Best-effort removal of converter temp workspaces; never throws.</summary>
public static class WorkspaceCleanup
{
    public static async Task DeleteWithRetryAsync(string directory, int attempts = 4, int delayMs = 100)
    {
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            try
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (attempt == attempts - 1) return; // swept at next startup
                await Task.Delay(delayMs * (attempt + 1)).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Removes workspace directories older than <paramref name="maxAge"/> left behind by crashed runs.</summary>
    public static void SweepStale(string root, TimeSpan maxAge)
    {
        try
        {
            if (!Directory.Exists(root)) return;
            var cutoff = DateTime.UtcNow - maxAge;
            foreach (var dir in Directory.EnumerateDirectories(root).Where(d => Path.GetFileName(d).Length == 32))
            {
                try
                {
                    if (Directory.GetLastWriteTimeUtc(dir) < cutoff) Directory.Delete(dir, recursive: true);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
