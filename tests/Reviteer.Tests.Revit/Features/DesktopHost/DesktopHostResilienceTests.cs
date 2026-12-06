using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.EnvironmentHealth;
using Reviteer.Desktop.Features.Health;
using Reviteer.Desktop.Features.ProcessWatchdog;
using Reviteer.Desktop.Features.ScopedMcp;
using Reviteer.Ingestion.Features.FallbackChain;
using Xunit;

namespace Reviteer.Tests.Revit.Features.DesktopHost;

public sealed class DesktopHostResilienceTests
{
    private sealed class EchoHandler(string method, Func<Task<IpcResponseEnvelope>>? run = null) : IIpcRequestHandler
    {
        public string Method => method;
        public Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken) =>
            run is null ? Task.FromResult(new IpcResponseEnvelope(request.Id, true)) : run();
    }

    private static string Request(string id, string method) =>
        JsonSerializer.Serialize(new IpcRequestEnvelope(id, method), ReviteerJsonContext.Default.IpcRequestEnvelope);

    [Fact]
    public async Task FailedSendDoesNotStallLaterResponses()
    {
        var dispatcher = new IpcDispatcher([new EchoHandler("a")], NullLogger<IpcDispatcher>.Instance);
        var sent = new List<string>();
        var calls = 0;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var run = dispatcher.RunAsync(json =>
        {
            if (Interlocked.Increment(ref calls) == 1) throw new InvalidOperationException("webview gone");
            lock (sent) sent.Add(json);
        }, cts.Token);

        dispatcher.EnqueueRawMessage(Request("1", "a"));
        dispatcher.EnqueueRawMessage(Request("2", "a"));
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline) { lock (sent) if (sent.Count > 0) break; await Task.Delay(20, TestContext.Current.CancellationToken); }
        dispatcher.Complete();
        await run;

        Assert.Single(sent);
    }

    [Fact]
    public async Task HandlerErrorMessageIsRedacted()
    {
        var handler = new EchoHandler("boom", () => throw new IOException(@"Cannot open C:\Users\alice\secret.dwg from https://host.example/x?k=1"));
        var dispatcher = new IpcDispatcher([handler], NullLogger<IpcDispatcher>.Instance);
        var sent = new List<string>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var run = dispatcher.RunAsync(json => { lock (sent) sent.Add(json); }, cts.Token);
        dispatcher.EnqueueRawMessage(Request("1", "boom"));
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline) { lock (sent) if (sent.Count > 0) break; await Task.Delay(20, TestContext.Current.CancellationToken); }
        dispatcher.Complete();
        await run;

        Assert.DoesNotContain("alice", sent[0]);
        Assert.DoesNotContain("host.example", sent[0]);
        Assert.Contains("[path]", sent[0]);
    }

    [Fact]
    public async Task McpSurvivesMalformedAndOversizedLines()
    {
        var server = new McpJsonRpcServer(new ScopedMcpToolHost([]));
        var input = new StringReader(string.Join('\n',
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":42}",
            "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":{}}}",
            new string('x', McpLimit() + 1),
            "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"ping\"}"));
        var output = new StringWriter();

        await server.RunAsync(input, output, TestContext.Current.CancellationToken);

        Assert.Contains("\"id\":3", output.ToString());
        Assert.Contains("line too long", output.ToString());
    }

    [Fact]
    public async Task WatchdogProbeFailureOfAnyTypeIsAMissNotACrash()
    {
        var dog = new RevitProcessWatchdog(
            (CancellationToken _) => Task.FromException<bool>(new InvalidOperationException("unexpected")), () => true, TimeProvider.System);

        await dog.SampleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(RevitRecoveryState.WaitingForRevit, dog.Snapshot.State);
    }

    [Fact]
    public void HostRedactorStripsPathsUrlsAndSecrets()
    {
        var text = HostRedactor.Redact(@"fail D:\proj\a.dwg via https://x.test/a Bearer abcdefghijkl1234");
        Assert.DoesNotContain("proj", text);
        Assert.DoesNotContain("x.test", text);
        Assert.DoesNotContain("abcdefghijkl", text);
    }

    [Fact]
    public async Task CrashLogWritesRedactedEntry()
    {
        var dir = Path.Combine(Path.GetTempPath(), "reviteer-crash-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = new CrashLog(dir).Write("test", new InvalidOperationException(@"bad C:\Secret\file.dwg"));
            Assert.NotNull(path);
            var content = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
            Assert.Contains("InvalidOperationException", content);
            Assert.DoesNotContain("Secret", content);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task InstallEndpointRequiresLicenseAcceptance()
    {
        var service = new EnvironmentHealthService(new LocalFallbackDetector());
        var handler = new EnvironmentInstallHandler(service);

        var refused = await handler.HandleAsync(new("1", "environment.install"), TestContext.Current.CancellationToken);

        Assert.False(refused.Ok);
        Assert.Equal("idle", service.Poll().Status);
        Assert.False(EnvironmentInstallHandler.HasAcceptedLicense("{\"licenseAccepted\":\"yes\"}"));
        Assert.True(EnvironmentInstallHandler.HasAcceptedLicense("{\"licenseAccepted\":true}"));
    }

    private static int McpLimit() => 1024 * 1024;
}
