using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.Health;
using Reviteer.Desktop.Features.RevitIpc;
using Reviteer.RevitBridge.Features.NamedPipeServer;
using Xunit;

namespace Reviteer.Tests.Revit;

public sealed class NamedPipeIpcRoundTripTests
{
    [Fact]
    public void PipeSecurityRestrictsAccessStrictlyToCurrentUserSid()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var currentUser = WindowsIdentity.GetCurrent().User;
        Assert.NotNull(currentUser);

        var security = PipeSecurityFactory.CreateCurrentUserPipeSecurity(currentUser);
        Assert.True(security.AreAccessRulesProtected);
        Assert.Equal(currentUser, security.GetOwner(typeof(SecurityIdentifier)));

        var rules = security.GetAccessRules(
            includeExplicit: true,
            includeInherited: false,
            typeof(SecurityIdentifier))
            .Cast<PipeAccessRule>()
            .ToArray();

        var singleRule = Assert.Single(rules);
        Assert.Equal(currentUser, singleRule.IdentityReference);
        Assert.Equal(AccessControlType.Allow, singleRule.AccessControlType);
        Assert.Equal(PipeAccessRights.FullControl, singleRule.PipeAccessRights);
    }

    [Fact]
    public async Task PingAndCommandFramingRoundTripThroughNamedPipe()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var pipeName = CreateTestPipeName();
        var ct = TestContext.Current.CancellationToken;

        var serverServices = new ServiceCollection();
        serverServices.AddNamedPipeServer(o => o.PipeName = pipeName);
        serverServices.AddSingleton<IRevitPipeCommandHandler, EchoPingHandler>();
        await using var serverProvider = serverServices.BuildServiceProvider();

        var server = serverProvider.GetRequiredService<RevitNamedPipeServer>();
        await server.StartAsync(ct);

        var clientServices = new ServiceCollection();
        clientServices.AddRevitIpc(o => o.PipeName = pipeName);
        await using var clientProvider = clientServices.BuildServiceProvider();

        var client = clientProvider.GetRequiredService<IRevitIpcClient>();

        var pong = await client.PingAsync("2026-11-29T00:00:00Z", ct);
        Assert.Equal("ok", pong.Status);
        Assert.False(string.IsNullOrWhiteSpace(pong.Version));
        Assert.True(DateTimeOffset.TryParse(pong.ServerTimestampUtc, out _));

        var echoed = await client.SendCommandAsync(
            method: "echo.ping",
            payload: new PingPayload("hello-revit"),
            requestTypeInfo: ReviteerJsonContext.Default.PingPayload,
            responseTypeInfo: ReviteerJsonContext.Default.PingPayload,
            cancellationToken: ct);
        Assert.NotNull(echoed);
        Assert.Equal("hello-revit", echoed.ClientTimestamp);

        var unknownResponse = await client.SendAsync(
            new IpcRequestEnvelope(Id: "req-unknown", Method: "does.not.exist"),
            ct);
        Assert.Equal("req-unknown", unknownResponse.Id);
        Assert.False(unknownResponse.Ok);
        Assert.Contains("Unknown IPC method", unknownResponse.Error, StringComparison.Ordinal);

        await server.StopAsync(ct);
    }

    [Fact]
    public async Task PhotinoIpcDispatcherForwardsRevitPingOverNamedPipe()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var pipeName = CreateTestPipeName();
        var ct = TestContext.Current.CancellationToken;

        await using var server = new RevitNamedPipeServer(
            new NamedPipeServerOptions { PipeName = pipeName },
            [new PipePingCommandHandler()],
            NullLogger<RevitNamedPipeServer>.Instance);
        await server.StartAsync(ct);

        var desktopServices = new ServiceCollection();
        desktopServices.AddLogging();
        desktopServices.AddRevitIpc(o => o.PipeName = pipeName);
        desktopServices.AddSingleton<IpcDispatcher>();
        await using var provider = desktopServices.BuildServiceProvider();

        var dispatcher = provider.GetRequiredService<IpcDispatcher>();
        using var dispatchCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var sentResponses = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        var runTask = dispatcher.RunAsync(json => sentResponses.TrySetResult(json), dispatchCts.Token);

        var request = new IpcRequestEnvelope(
            Id: "ui-1",
            Method: "revit.ping",
            PayloadJson: JsonSerializer.Serialize(new PingPayload("ui-ts"), ReviteerJsonContext.Default.PingPayload));
        dispatcher.EnqueueRawMessage(JsonSerializer.Serialize(request, ReviteerJsonContext.Default.IpcRequestEnvelope));

        var responseJson = await sentResponses.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        var response = JsonSerializer.Deserialize(responseJson, ReviteerJsonContext.Default.IpcResponseEnvelope);
        Assert.NotNull(response);
        Assert.Equal("ui-1", response.Id);
        Assert.True(response.Ok);

        var pong = JsonSerializer.Deserialize(response.PayloadJson!, ReviteerJsonContext.Default.PongResponse);
        Assert.NotNull(pong);
        Assert.Equal("ok", pong.Status);

        await dispatchCts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runTask);
    }

    [Fact]
    public async Task ConcurrentRequestsSerializeCleanlyWithoutCorruptingFrames()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var pipeName = CreateTestPipeName();
        var ct = TestContext.Current.CancellationToken;

        await using var server = new RevitNamedPipeServer(
            new NamedPipeServerOptions { PipeName = pipeName },
            [new PipePingCommandHandler()],
            NullLogger<RevitNamedPipeServer>.Instance);
        await server.StartAsync(ct);

        await using var client = new RevitIpcClient(
            new RevitIpcOptions { PipeName = pipeName },
            NullLogger<RevitIpcClient>.Instance);

        var tasks = Enumerable.Range(0, 12)
            .Select(i => client.PingAsync($"ts-{i}", ct))
            .ToArray();

        var results = await Task.WhenAll(tasks);
        Assert.Equal(12, results.Length);
        Assert.All(results, r => Assert.Equal("ok", r.Status));
    }

    [Fact]
    public async Task PayloadCapRejectsOversizedFramesOnClientAndServer()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var pipeName = CreateTestPipeName();
        var ct = TestContext.Current.CancellationToken;

        await using var server = new RevitNamedPipeServer(
            new NamedPipeServerOptions { PipeName = pipeName, MaxPayloadBytes = 384 },
            [new PipePingCommandHandler()],
            NullLogger<RevitNamedPipeServer>.Instance);
        await server.StartAsync(ct);

        await using var cappedClient = new RevitIpcClient(
            new RevitIpcOptions { PipeName = pipeName, MaxPayloadBytes = 384 },
            NullLogger<RevitIpcClient>.Instance);

        var largePayload = new string('x', 512);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            cappedClient.SendAsync(new IpcRequestEnvelope("big-1", "ping", largePayload), ct));

        await using var rawPipe = new NamedPipeClientStream(
            ".",
            pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);
        await rawPipe.ConnectAsync(ct);

        var oversizedHeader = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(oversizedHeader, 1024);
        await rawPipe.WriteAsync(oversizedHeader, ct);
        await rawPipe.FlushAsync(ct);

        var probeBuffer = new byte[1];
        var readBytes = await rawPipe.ReadAsync(probeBuffer, ct);
        Assert.Equal(0, readBytes);

        var healthyPong = await cappedClient.PingAsync("after-cap", ct);
        Assert.Equal("ok", healthyPong.Status);
    }

    [Fact]
    public async Task ConnectAndRequestTimeoutsThrowTimeoutExceptionAndRecover()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var ct = TestContext.Current.CancellationToken;
        var missingPipeName = CreateTestPipeName();

        await using var missingClient = new RevitIpcClient(
            new RevitIpcOptions
            {
                PipeName = missingPipeName,
                ConnectTimeout = TimeSpan.FromMilliseconds(150)
            },
            NullLogger<RevitIpcClient>.Instance);

        await Assert.ThrowsAsync<TimeoutException>(() => missingClient.PingAsync(cancellationToken: ct));

        var slowPipeName = CreateTestPipeName();
        await using var server = new RevitNamedPipeServer(
            new NamedPipeServerOptions { PipeName = slowPipeName, RequestTimeout = TimeSpan.FromSeconds(5) },
            [new PipePingCommandHandler(), new DelayedCommandHandler(TimeSpan.FromSeconds(2))],
            NullLogger<RevitNamedPipeServer>.Instance);
        await server.StartAsync(ct);

        await using var timeoutClient = new RevitIpcClient(
            new RevitIpcOptions
            {
                PipeName = slowPipeName,
                ConnectTimeout = TimeSpan.FromSeconds(2),
                RequestTimeout = TimeSpan.FromMilliseconds(150)
            },
            NullLogger<RevitIpcClient>.Instance);

        await Assert.ThrowsAsync<TimeoutException>(() =>
            timeoutClient.SendAsync(new IpcRequestEnvelope("slow-1", "slow.cmd"), ct));

        var fastPong = await timeoutClient.PingAsync("fast-recovery", ct);
        Assert.Equal("ok", fastPong.Status);
    }

    [Fact]
    public async Task DisconnectedReusedPipeDoesNotResendAlreadyDispatchedRequest()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var pipeName = CreateTestPipeName();
        var ct = TestContext.Current.CancellationToken;
        var invokeCount = 0;

        await using var server = new RevitNamedPipeServer(
            new NamedPipeServerOptions { PipeName = pipeName },
            [
                new PipePingCommandHandler(),
                new DelegateCommandHandler("drop.after.read", async (_, _) =>
                {
                    Interlocked.Increment(ref invokeCount);
                    await Task.Delay(TimeSpan.FromMilliseconds(50), ct).ConfigureAwait(false);
                    throw new EndOfStreamException("Simulated drop");
                })
            ],
            NullLogger<RevitNamedPipeServer>.Instance);
        await server.StartAsync(ct);

        await using var client = new RevitIpcClient(
            new RevitIpcOptions { PipeName = pipeName, RequestTimeout = TimeSpan.FromSeconds(5) },
            NullLogger<RevitIpcClient>.Instance);

        await client.PingAsync("warm", ct);
        var response = await client.SendAsync(new IpcRequestEnvelope("drop-1", "drop.after.read"), ct);
        Assert.False(response.Ok);
        Assert.Equal(1, invokeCount);
    }

    [Fact]
    public async Task CallerCancellationThrowsOperationCanceledException()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var pipeName = CreateTestPipeName();
        var ct = TestContext.Current.CancellationToken;

        await using var server = new RevitNamedPipeServer(
            new NamedPipeServerOptions { PipeName = pipeName },
            [new DelayedCommandHandler(TimeSpan.FromSeconds(5))],
            NullLogger<RevitNamedPipeServer>.Instance);
        await server.StartAsync(ct);

        await using var client = new RevitIpcClient(
            new RevitIpcOptions { PipeName = pipeName, RequestTimeout = TimeSpan.FromSeconds(10) },
            NullLogger<RevitIpcClient>.Instance);

        using var callerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        callerCts.CancelAfter(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.SendAsync(new IpcRequestEnvelope("cancel-1", "slow.cmd"), callerCts.Token));
    }

    [Fact]
    public async Task MalformedOrInvalidSchemaEnvelopeClosesConnectionAndServerStaysHealthy()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var pipeName = CreateTestPipeName();
        var ct = TestContext.Current.CancellationToken;

        await using var server = new RevitNamedPipeServer(
            new NamedPipeServerOptions { PipeName = pipeName },
            [new PipePingCommandHandler()],
            NullLogger<RevitNamedPipeServer>.Instance);
        await server.StartAsync(ct);

        await using (var rawPipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await rawPipe.ConnectAsync(ct);

            var invalidJson = System.Text.Encoding.UTF8.GetBytes("{\"id\":\"\",\"method\":\"ping\"}");
            var frame = new byte[4 + invalidJson.Length];
            BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(0, 4), invalidJson.Length);
            invalidJson.CopyTo(frame.AsSpan(4));

            await rawPipe.WriteAsync(frame, ct);
            await rawPipe.FlushAsync(ct);

            var probe = new byte[1];
            Assert.Equal(0, await rawPipe.ReadAsync(probe, ct));
        }

        await using var client = new RevitIpcClient(
            new RevitIpcOptions { PipeName = pipeName },
            NullLogger<RevitIpcClient>.Instance);
        var pong = await client.PingAsync("after-invalid-schema", ct);
        Assert.Equal("ok", pong.Status);
    }

    private static string CreateTestPipeName() => $"reviteer-test-{Guid.NewGuid():N}";

    private sealed class EchoPingHandler : IRevitPipeCommandHandler
    {
        public string Method => "echo.ping";

        public Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new IpcResponseEnvelope(request.Id, Ok: true, PayloadJson: request.PayloadJson));
        }
    }

    private sealed class DelayedCommandHandler(TimeSpan delay) : IRevitPipeCommandHandler
    {
        public string Method => "slow.cmd";

        public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
        {
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            return new IpcResponseEnvelope(request.Id, Ok: true);
        }
    }

    private sealed class DelegateCommandHandler(string method, Func<IpcRequestEnvelope, CancellationToken, Task<IpcResponseEnvelope>> callback)
        : IRevitPipeCommandHandler
    {
        public string Method => method;
        public Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken) =>
            callback(request, cancellationToken);
    }
}
