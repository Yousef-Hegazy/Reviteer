using System.Runtime.Versioning;
using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.Health;

namespace Reviteer.Desktop.Features.AiProviders;

[SupportedOSPlatform("windows")]
public sealed class GuidedQuestionHandler(GuidedQuestionService service) : IProgressIpcRequestHandler
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public string Method => "ai.guidedQuestions";

    public Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken) =>
        HandleAsync(request, static _ => { }, cancellationToken);

    public async Task<IpcResponseEnvelope> HandleAsync(
        IpcRequestEnvelope request,
        Action<string> reportProgress,
        CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(request.PayloadJson ?? "{}");
        var payload = document.RootElement.Deserialize<GuidedQuestionCommand>(Json)
            ?? throw new JsonException("Missing guided conversion command.");
        if (string.IsNullOrWhiteSpace(payload.Operation))
            throw new JsonException("Guided conversion operation is required.");

        object response;
        if (payload.Operation == "snapshot")
        {
            response = service.Snapshot(payload.IntentId, payload.SinceSequence ?? 0);
        }
        else if (payload.Operation is "prepare" or "run" or "answer" or "revalidate" or "reset" or "handoff" or "cancel")
        {
            response = await service.ExecuteAsync(payload, snapshot =>
                reportProgress(JsonSerializer.Serialize(new
                {
                    method = Method,
                    intentId = payload.IntentId,
                    sequence = snapshot.Sequence,
                    snapshot
                }, Json)), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            throw new ArgumentException("Unsupported guided conversion operation.");
        }

        return new(request.Id, true, JsonSerializer.Serialize(response, Json));
    }
}
