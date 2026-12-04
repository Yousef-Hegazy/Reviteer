using System.IO.Compression;
using System.Text.Json;

namespace Reviteer.Desktop.Features.ProcessWatchdog;

public sealed class DiagnosticZipExporter
{
    public async Task ExportAsync(string destination, RevitWatchdogSnapshot snapshot, CancellationToken cancellationToken)
    {
        destination = Path.GetFullPath(destination);
        if (!string.Equals(Path.GetExtension(destination), ".zip", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Choose a .zip file for the diagnostic bundle.", nameof(destination));
        }

        var temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".reviteer-{Guid.NewGuid():N}.tmp");
        var created = false;
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 4096, useAsync: true))
            {
                created = true;
                await using var archive = await ZipArchive.CreateAsync(file, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                var entry = archive.CreateEntry("watchdog.json");
                entry.LastWriteTime = DateTimeOffset.UnixEpoch.AddYears(10);
                await using var content = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);

                // An allowlist avoids copying secrets and identifiers from logs, paths, projects or exceptions.
                await JsonSerializer.SerializeAsync(content, new
                {
                    schemaVersion = 1,
                    revitState = snapshot.State.ToString(),
                    consecutiveMisses = snapshot.ConsecutiveMisses
                }, cancellationToken: cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination);
            created = false;
        }
        finally
        {
            if (created)
            {
                File.Delete(temporary);
            }
        }
    }
}
