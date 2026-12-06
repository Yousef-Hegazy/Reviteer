
using System.ComponentModel;
using System.Diagnostics;

namespace Reviteer.Ingestion.Features.FallbackChain;

/// <summary>Tries installed converters in order; the caller consumes the DXF before the isolated workspace is removed.</summary>
public sealed class LocalFallbackChain(LocalFallbackDetector detector, TimeSpan timeout, Func<ProcessStartInfo, TimeSpan, CancellationToken, Task<bool>>? runner = null)
{
    public async Task<T?> TryConvertAsync<T>(string inputPath, Func<string, LocalConverter, CancellationToken, Task<T?>> consume, CancellationToken cancellationToken = default) where T : class
    {
        ArgumentNullException.ThrowIfNull(consume);

        if (!string.Equals(Path.GetExtension(inputPath), ".dwg", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("A DWG input is required.", nameof(inputPath));
        var converters = await detector.DetectAsync(cancellationToken).ConfigureAwait(false);
        foreach (var converter in converters)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await TryOneAsync(converter, inputPath, consume, cancellationToken).ConfigureAwait(false);
            if (result is not null) return result;
        }
        return null;
    }

    private async Task<T?> TryOneAsync<T>(LocalConverter converter, string inputPath, Func<string, LocalConverter, CancellationToken, Task<T?>> consume, CancellationToken token) where T : class
    {
        var root = Path.Combine(Path.GetTempPath(), "Reviteer", Guid.NewGuid().ToString("N"));
        try
        {
            var input = Path.Combine(root, "in");
            var output = Path.Combine(root, "out");
            Directory.CreateDirectory(input);
            Directory.CreateDirectory(output);
            await using (var source = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true))
            await using (var destination = new FileStream(Path.Combine(input, "input.dwg"), FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                await source.CopyToAsync(destination, token).ConfigureAwait(false);
            var script = Path.Combine(root, "convert.scr");
            // Fixed workspace names avoid injecting user-controlled paths into AutoCAD's script language.
            var outputFile = Path.Combine(output, "input.dxf");
            await File.WriteAllTextAsync(script, $"FILEDIA\n0\nDXFOUT\n\"{outputFile}\"\n\nQUIT\n", token).ConfigureAwait(false);
            var info = ConverterCommand.Create(converter, input, output, script);
            try
            {
                if (!await (runner ?? ConverterProcess.RunAsync)(info, timeout, token).ConfigureAwait(false) || !File.Exists(outputFile)) return null;
                return await consume(outputFile, converter, token).ConfigureAwait(false);
            }
            catch (Win32Exception) { return null; }
        }
        finally
        {
            await WorkspaceCleanup.DeleteWithRetryAsync(root).ConfigureAwait(false);
        }
    }
}
