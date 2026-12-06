using System.IO.Pipes;
using System.Security.Principal;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.RevitIpc;
using Reviteer.RevitBridge.Features.NamedPipeServer;
using Xunit;

namespace Reviteer.Tests.Revit;

public sealed class NamedPipeServerHardeningTests
{
    private static string PipeName() => $"reviteer-test-{Guid.NewGuid():N}";

    [Fact]
    public async Task AcceptLoopSurvivesStreamCreationFailureAndKeepsServing()
    {
        if (!OperatingSystem.IsWindows()) return;
        var ct = TestContext.Current.CancellationToken;
        var pipeName = PipeName();
        var options = new NamedPipeServerOptions { PipeName = pipeName, MaxConcurrentInstances = 4, AcceptRetryDelay = TimeSpan.FromMilliseconds(20) };
        await using var server = new RevitNamedPipeServer(options, [new PipePingCommandHandler()], NullLogger<RevitNamedPipeServer>.Instance);

        var calls = 0;
        server.StreamFactoryOverride = () =>
        {
            // Call 1 = start, call 2 = first loop iteration (fails), call 3+ real.
            if (Interlocked.Increment(ref calls) == 2) throw new IOException("simulated accept failure");
            return NamedPipeServerStreamAcl.Create(
                pipeName, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0,
                PipeSecurityFactory.CreateCurrentUserPipeSecurity(WindowsIdentity.GetCurrent().User!));
        };
        await server.StartAsync(ct);

        await using var first = new RevitIpcClient(new RevitIpcOptions { PipeName = pipeName }, NullLogger<RevitIpcClient>.Instance);
        Assert.Equal("ok", (await first.PingAsync("a", ct)).Status);

        await using var second = new RevitIpcClient(new RevitIpcOptions { PipeName = pipeName }, NullLogger<RevitIpcClient>.Instance);
        var pong = await second.PingAsync("b", ct).WaitAsync(TimeSpan.FromSeconds(10), ct);
        Assert.Equal("ok", pong.Status);
        Assert.True(calls >= 3);
    }

    [Fact]
    public async Task IdleConnectionIsDroppedAfterIdleReadTimeout()
    {
        if (!OperatingSystem.IsWindows()) return;
        var ct = TestContext.Current.CancellationToken;
        var pipeName = PipeName();
        await using var server = new RevitNamedPipeServer(
            new NamedPipeServerOptions { PipeName = pipeName, IdleReadTimeout = TimeSpan.FromMilliseconds(200) },
            [new PipePingCommandHandler()],
            NullLogger<RevitNamedPipeServer>.Instance);
        await server.StartAsync(ct);

        await using var raw = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await raw.ConnectAsync(5000, ct);
        var buffer = new byte[1];
        var read = await raw.ReadAsync(buffer, ct).AsTask().WaitAsync(TimeSpan.FromSeconds(10), ct);
        Assert.Equal(0, read);
    }

    [Fact]
    public async Task HandlerExceptionTextIsNotReturnedToClient()
    {
        if (!OperatingSystem.IsWindows()) return;
        var ct = TestContext.Current.CancellationToken;
        var pipeName = PipeName();
        await using var server = new RevitNamedPipeServer(
            new NamedPipeServerOptions { PipeName = pipeName },
            [new ThrowingHandler()],
            NullLogger<RevitNamedPipeServer>.Instance);
        await server.StartAsync(ct);

        await using var client = new RevitIpcClient(new RevitIpcOptions { PipeName = pipeName }, NullLogger<RevitIpcClient>.Instance);
        var response = await client.SendAsync(new IpcRequestEnvelope("t-1", "boom"), ct);

        Assert.False(response.Ok);
        Assert.StartsWith("IPC_HANDLER_FAILED", response.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", response.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(@"\\server\share\model.rvt")]
    [InlineData(@"\\?\C:\temp\model.rvt")]
    [InlineData(@"C:\temp\..\model.rvt")]
    [InlineData(@"C:\temp\model.txt")]
    [InlineData(@"relative\model.rvt")]
    public void PathGuardRejectsUncAndUnsafePaths(string path)
    {
        Assert.Throws<ArgumentException>(() => PipePathGuard.ValidateLocalPath(path, ".rvt"));
    }

    [Fact]
    public void PathGuardRejectsReparsePointsAndAcceptsLocalMissingLeaf()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), $"reviteer-guard-{Guid.NewGuid():N}");
        var target = Path.Combine(root, "target");
        var link = Path.Combine(root, "link");
        Directory.CreateDirectory(target);
        try
        {
            PipePathGuard.ValidateLocalPath(Path.Combine(target, "out.rvt"), ".rvt");

            try
            {
                Directory.CreateSymbolicLink(link, target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return; // symlink creation needs privilege on this machine
            }

            Assert.Throws<ArgumentException>(() => PipePathGuard.ValidateLocalPath(Path.Combine(link, "out.rvt"), ".rvt"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void FileLoggerWritesEntriesToLogDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"reviteer-log-{Guid.NewGuid():N}");
        try
        {
            using var provider = new BridgeFileLoggerProvider(dir);
#pragma warning disable CA1848
            provider.CreateLogger("Test").LogError(new InvalidOperationException("kaboom"), "startup failed");
#pragma warning restore CA1848

            var file = Assert.Single(Directory.GetFiles(dir, "revit-bridge-*.log"));
            var text = File.ReadAllText(file); // hygiene-ignore: test reads a tiny temp log
            Assert.Contains("startup failed", text, StringComparison.Ordinal);
            Assert.Contains("kaboom", text, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    private sealed class ThrowingHandler : IRevitPipeCommandHandler
    {
        public string Method => "boom";

        public Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException(@"Cannot open C:\Users\secret\model.rvt");
    }
}
