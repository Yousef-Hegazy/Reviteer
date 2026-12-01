using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Reviteer.Desktop;
using Reviteer.Desktop.Features.ConversionPipeline;
using Reviteer.Desktop.Features.Health;

Console.InputEncoding = Encoding.UTF8;
Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

var smokeCadFile = Environment.GetEnvironmentVariable("REVITEER_SMOKE_CAD_FILE");
var smokeOutputFile = Environment.GetEnvironmentVariable("REVITEER_SMOKE_OUTPUT_FILE");

await using var provider = global::Reviteer.Desktop.Program.BuildServiceProvider(services =>
{
    if (!string.IsNullOrWhiteSpace(smokeCadFile) || !string.IsNullOrWhiteSpace(smokeOutputFile))
    {
        var picker = new SmokePicker(smokeCadFile, smokeOutputFile);
        services.AddSingleton<ICadPicker>(picker);
        services.AddSingleton<IOutputPicker>(picker);
    }
});

var dispatcher = provider.GetRequiredService<IpcDispatcher>();
var outputGate = new object();
using var cts = new CancellationTokenSource();

var dispatchTask = Task.Run(async () =>
{
    await dispatcher.RunAsync(responseJson =>
    {
        lock (outputGate)
        {
            Console.Out.WriteLine(responseJson);
            Console.Out.Flush();
        }
    }, cts.Token).ConfigureAwait(false);
}, cts.Token);

while (true)
{
    var line = await Console.In.ReadLineAsync(cts.Token).ConfigureAwait(false);
    if (line is null)
    {
        break;
    }

    if (!string.IsNullOrWhiteSpace(line))
    {
        dispatcher.EnqueueRawMessage(line);
    }
}

dispatcher.Complete();
try
{
    await dispatchTask.ConfigureAwait(false);
}
catch (OperationCanceledException)
{
}

internal sealed class SmokePicker(string? cadFile, string? outputFile) : ICadPicker, IOutputPicker
{
    public Task<string[]> PickAsync() =>
        Task.FromResult(string.IsNullOrWhiteSpace(cadFile) ? Array.Empty<string>() : [cadFile]);

    public Task<string?> PickOutputAsync(string? initialDirectory, string? defaultFileName) =>
        Task.FromResult(outputFile);
}
