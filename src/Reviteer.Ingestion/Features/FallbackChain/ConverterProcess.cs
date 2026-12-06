using System.ComponentModel;
using System.Diagnostics;

namespace Reviteer.Ingestion.Features.FallbackChain;

public static class ConverterProcess
{
    internal static readonly TimeSpan PostKillWait = TimeSpan.FromSeconds(5);

    public static async Task<bool> RunAsync(ProcessStartInfo startInfo, TimeSpan timeout, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromMinutes(10)) throw new ArgumentOutOfRangeException(nameof(timeout));
        using var process = new Process { StartInfo = startInfo };
        if (!process.Start()) return false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout);
        try { await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (Exception killError) when (killError is InvalidOperationException or Win32Exception or NotSupportedException) { }
            using var postKill = new CancellationTokenSource(PostKillWait);
            try { await process.WaitForExitAsync(postKill.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { /* process is stuck; abandon it rather than hang the conversion */ }
            token.ThrowIfCancellationRequested();
            return false;
        }
        return process.ExitCode == 0;
    }
}
