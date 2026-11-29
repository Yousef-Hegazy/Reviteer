using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.ModelBuilder;

namespace Reviteer.RevitBridge.Features.NamedPipeServer;

public sealed class PipeBuildModelCommandHandler(ModelBuilder.ModelBuilder builder) : IRevitPipeCommandHandler
{
    public string Method => "buildModel";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.PayloadJson)) throw new JsonException("Build request is required.");
        var payload = JsonSerializer.Deserialize(request.PayloadJson, ReviteerJsonContext.Default.BuildRevitModelRequest)
            ?? throw new JsonException("Build request cannot be null.");
        ValidatePath(payload.OutputRvtPath, ".rvt");
        if (payload.TemplatePath is not null) ValidatePath(payload.TemplatePath, ".rte");
        var result = await builder.BuildAsync(payload, cancellationToken: cancellationToken).ConfigureAwait(false);
        return new(request.Id, true, JsonSerializer.Serialize(result, ReviteerJsonContext.Default.BuildRevitModelResponse));
    }

    private static void ValidatePath(string path, string extension)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !string.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase) || !string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"A canonical absolute {extension} path is required.");
    }
}
