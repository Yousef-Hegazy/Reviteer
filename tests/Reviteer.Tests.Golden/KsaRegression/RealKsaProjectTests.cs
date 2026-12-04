using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Serialization.Metadata;
using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.RevitIpc;
using Xunit;

namespace Reviteer.Desktop.Features.ConversionPipeline.Tests;

public sealed partial class AcceptanceMatrixTests
{
    [Fact]
    public async Task RealKsaProjectMatchesModelAndQaReportGoldens()
    {
        var configuredPath = Environment.GetEnvironmentVariable("REVITEER_KSA_PROJECT_DWG");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(configuredPath), "Set REVITEER_KSA_PROJECT_DWG to the approved local project drawing.");
        var fixture = Path.GetFullPath(configuredPath!);
        Assert.True(File.Exists(fixture), "The configured KSA project drawing does not exist.");
        var token = TestContext.Current.CancellationToken;
        var bridge = new RecordingRevitBridge();
        OverrideStore? overrides = null;
        var (_, facade, _, outputDirectory) = CreateHarness(Path.GetDirectoryName(fixture)!,
            (guard, directory) => overrides = new OverrideStore(guard, Path.Combine(directory, "overrides")), bridge);
        using var review = overrides!;
        try
        {
            var request = new ConversionRequest([fixture], ShippedProfile, null, Path.Combine(outputDirectory, "project.rvt"));
            var unreviewed = await facade.PreviewAsync(request, token);
            var layers = unreviewed.RawCadGraph.Entities.ToDictionary(e => e.Id, e => e.Layer);
            var acceptedLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var diagnostic in unreviewed.Diagnostics)
            {
                var suggestions = diagnostic.SuggestedRemappings;
                var suggestion = suggestions.Count > 0 ? suggestions[0] : null;
                if (suggestion?.Category is not ("Walls" or "Columns") ||
                    !layers.TryGetValue(diagnostic.ElementId, out var layer) || !acceptedLayers.Add(layer))
                {
                    continue;
                }

                await review.SetTier1Async(request, new Tier1Override(
                    diagnostic.ElementId, layer, true, suggestion.Category, suggestion.Category == "Walls" ? "Generic - 200mm" : "UC-Universal Columns-Column", "Ground Floor", 3000, 0), token);
            }

            var first = await facade.ConvertAsync(request, cancellationToken: token);
            var model = SerializeModel(bridge.Model);
            Assert.NotEmpty(bridge.Model.Walls);
            var report = await ExportReportAsync(first, token);

            var second = await facade.ConvertAsync(request, cancellationToken: token);
            Assert.Equal(model, SerializeModel(bridge.Model));
            Assert.Equal(report, await ExportReportAsync(second, token));

            using var drawing = File.OpenRead(fixture);
            var actual = new[]
            {
                Convert.ToHexString(await SHA256.HashDataAsync(drawing, token)),
                Convert.ToHexString(SHA256.HashData(model)),
                Convert.ToHexString(SHA256.HashData(report))
            };
            var expected = await File.ReadAllLinesAsync(Path.Combine(RepoRoot, "tests", "Reviteer.Tests.Golden",
                "KsaRegression", "Drawing.sha256"), token);
            Assert.True(expected.SequenceEqual(actual), $"Expected drawing, model, and QA report SHA-256 values. Actual: {string.Join(", ", actual)}");
        }
        finally
        {
            Directory.Delete(outputDirectory, recursive: true);
        }
    }

    private static byte[] SerializeModel(SemanticBuildingModel model) =>
        JsonSerializer.SerializeToUtf8Bytes(model, ReviteerJsonContext.Default.SemanticBuildingModel);

    private static async Task<byte[]> ExportReportAsync(ConversionResult result, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var start = new ProcessStartInfo("node")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = RepoRoot
        };
        start.ArgumentList.Add(Path.Combine("tests", "Reviteer.Tests.Golden", "KsaRegression", "export-qa-report.mjs"));
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the QA export worker.");
        using var report = new MemoryStream();
        try
        {
            var readReport = process.StandardOutput.BaseStream.CopyToAsync(report, timeout.Token);
            var readErrors = process.StandardError.ReadToEndAsync(timeout.Token);
            await JsonSerializer.SerializeAsync(process.StandardInput.BaseStream,
                new { format = "json", result, diagnostics = result.Warnings },
                JsonSerializerOptions.Web, timeout.Token);
            process.StandardInput.Close();
            await Task.WhenAll(readReport, readErrors, process.WaitForExitAsync(timeout.Token));
            Assert.True(process.ExitCode == 0, await readErrors);
            return report.ToArray();
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    private sealed class RecordingRevitBridge : IRevitIpcClient
    {
        public SemanticBuildingModel Model { get; private set; } = new();

        public Task<IpcResponseEnvelope> SendAsync(IpcRequestEnvelope request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<PongResponse> PingAsync(string? clientTimestamp = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<TResponse?> SendCommandAsync<TRequest, TResponse>(
            string method,
            TRequest payload,
            JsonTypeInfo<TRequest> requestTypeInfo,
            JsonTypeInfo<TResponse> responseTypeInfo,
            CancellationToken cancellationToken = default)
        {
            Assert.Equal("buildModel", method);
            var request = Assert.IsType<BuildRevitModelRequest>(payload);
            Model = request.Model;
            object response = new BuildRevitModelResponse(true, request.OutputRvtPath, [], [], [], 0, BuildOutcome.Usable);
            return Task.FromResult<TResponse?>((TResponse)response);
        }
    }
}
