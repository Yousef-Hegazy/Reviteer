using System.Globalization;
using System.Runtime.Versioning;
using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.ScopedMcp;

namespace Reviteer.Desktop.Features.AiProviders;

[SupportedOSPlatform("windows")]
public sealed partial class AiToolCallingOrchestrator
{
    public async Task<AiOrchestrationResult> ExecuteAsync(
        AiOrchestrationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ConversionQuestions is not { } questions)
            return await ExecuteCoreAsync(request, cancellationToken).ConfigureAwait(false);

        var session = questions.Session;
        await session.ExecutionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!session.TryBind(request.JobId))
                return QuestionFailure(request, AiProviderErrorCode.ValidationError, "Question session belongs to another conversion intent.");

            if (session.RequiresAdvancedReview)
                return QuestionFailure(request, AiProviderErrorCode.ValidationError, "Continue unresolved decisions in Advanced review.")
                    with
                { RequiresAdvancedReview = true };

            var tools = toolExecutor is ScopedMcpAiToolExecutor scopedExecutor
                ? BuildScopedMcpReadOnlyToolDefinitions(scopedExecutor.ToolHost)
                : [];
            var stream = tools.Count == 0 && questions.PreferStreaming && request.ProviderKind != AiProviderKind.ManagedDeepSeek &&
                ResolveClient(request.ProviderKind) is OpenAiCompatibleProviderClient;
            var messages = questions.BuildMessages(stream);
            var maxOutput = Math.Clamp(request.MaxOutputTokens, 16, 16384);

            var before = session.GetAvailableQuestions().ToDictionary(question => question.Id);
            var result = await ExecuteCoreAsync(request with
            {
                Messages = messages,
                Tools = tools.Count > 0 ? tools : null,
                ResponseFormat = stream ? AiResponseFormatKind.Text : AiResponseFormatKind.JsonObject,
                MaxToolRounds = tools.Count > 0 ? 12 : 1,
                MaxOutputTokens = maxOutput,
                AttemptId = session.NextAttempt().ToString(CultureInfo.InvariantCulture)
            }, cancellationToken).ConfigureAwait(false);

            if (!stream && result.Succeeded && !string.IsNullOrWhiteSpace(result.Content))
            {
                try
                {
                    PublishQuestions(questions, result.Content, incremental: false);
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
                {
                    var detail = result.Usage.CompletionTokens >= maxOutput
                        ? $"response reached {maxOutput} output tokens: {ex.Message}"
                        : ex.Message;
                    result = result with
                    {
                        Succeeded = false,
                        ErrorCode = AiProviderErrorCode.ValidationError,
                        ErrorMessage = $"Provider returned invalid conversion questions ({detail}).",
                        Telemetry = result.Telemetry with { Succeeded = false, ErrorCode = AiProviderErrorCode.ValidationError }
                    };
                }
            }

            await RecordQuestionDiagnosticsAsync(request.JobId, request.AttemptId, questions, cancellationToken)
                .ConfigureAwait(false);
            return result with
            {
                Content = null,
                Questions = session.GetAvailableQuestions().Where(question =>
                    !before.TryGetValue(question.Id, out var previous) || !ReferenceEquals(previous, question)).ToArray(),
                RequiresAdvancedReview = session.RequiresAdvancedReview
            };
        }
        catch (JsonException)
        {
            return QuestionFailure(request, AiProviderErrorCode.ValidationError, "Conversion question inputs are invalid.");
        }
        finally
        {
            session.ExecutionGate.Release();
        }
    }

    private static Task<AiChatCompletionResult> CompleteTurnAsync(
        IAiProviderClient client,
        AiChatCompletionRequest request,
        AiProviderExecutionContext context,
        ConversionQuestionContext? questions,
        CancellationToken cancellationToken)
    {
        if (questions is { PreferStreaming: true } && request.Tools is not { Count: > 0 } && client is OpenAiCompatibleProviderClient native)
        {
            return native.StreamQuestionsAsync(request, context,
                line => PublishQuestions(questions, line, incremental: true), cancellationToken);
        }

        return client.CompleteAsync(request, context, cancellationToken);
    }

    private async Task RecordQuestionDiagnosticsAsync(
        string jobId, string? attemptId, ConversionQuestionContext? questions, CancellationToken cancellationToken)
    {
        if (questions is null) return;
        var notes = questions.Session.DrainDiagnostics();
        if (notes.Count > 0 && responseTrace is not null)
            await responseTrace.RecordNoteAsync(jobId, attemptId, notes, cancellationToken).ConfigureAwait(false);
    }

    private static void PublishQuestions(ConversionQuestionContext context, string payload, bool incremental)
    {
        var accepted = context.Session.Accept(payload, incremental, context.EvidenceIds, context.Locale);
        if (accepted.Count > 0)
            context.Progress?.Report(accepted[^1]);
    }

    internal static IReadOnlyList<AiToolDefinition> BuildScopedMcpReadOnlyToolDefinitions(ScopedMcpToolHost? host)
    {
        if (host is null)
            return [];

        var definitions = new List<AiToolDefinition>();
        foreach (var tool in host.ListTools())
        {
            if (tool.Name is not ("reviteer.readiness.check" or "reviteer.standards.list" or "reviteer.standards.get" or
                "reviteer.preflight.get" or "reviteer.mapping.propose"))
                continue;

            var schemaJson = tool.Name switch
            {
                "reviteer.readiness.check" => """{"type":"object","properties":{},"additionalProperties":false}""",
                "reviteer.standards.list" => """{"type":"object","properties":{"maxItems":{"type":"integer"},"offset":{"type":"integer"}},"additionalProperties":false}""",
                "reviteer.standards.get" => """{"type":"object","properties":{"profileId":{"type":"string"},"maxLayerRules":{"type":"integer"},"offset":{"type":"integer"}},"required":["profileId"],"additionalProperties":false}""",
                "reviteer.preflight.get" => """{"type":"object","properties":{"fileScopeId":{"type":"string"},"expectedRevision":{"type":"integer"},"maxItems":{"type":"integer"},"offset":{"type":"integer"},"severityFilter":{"type":"string"}},"required":["fileScopeId"],"additionalProperties":false}""",
                "reviteer.mapping.propose" => """{"type":"object","properties":{"fileScopeId":{"type":"string"},"expectedRevision":{"type":"integer"},"expectedFingerprint":{"type":"string"},"proposals":{"type":"array","items":{"type":"object","properties":{"cadLayer":{"type":"string"},"elementId":{"type":"string"},"applyToLayer":{"type":"boolean"},"category":{"type":"string"},"family":{"type":"string"},"levelName":{"type":"string"},"heightMm":{"type":"number"},"sillMm":{"type":"number"},"rationale":{"type":"string"}},"required":["cadLayer","applyToLayer","category","family","levelName"]}}},"required":["fileScopeId","expectedRevision","expectedFingerprint","proposals"],"additionalProperties":false}""",
                _ => """{"type":"object","properties":{},"additionalProperties":true}"""
            };

            using var doc = JsonDocument.Parse(schemaJson);
            definitions.Add(new AiToolDefinition(
                ScopedMcpAiToolExecutor.ToWireToolName(tool.Name),
                tool.Description,
                doc.RootElement.Clone()));
        }

        return definitions;
    }

    private static AiOrchestrationResult QuestionFailure(
        AiOrchestrationRequest request, AiProviderErrorCode errorCode, string message) =>
        BuildFailedOrchestration(request.JobId, request.ProviderKind, request.ProfileId, request.ModelId,
            AiProviderCatalog.GetCustodyMode(request.ProviderKind), null, [],
            new AiTokenUsageSummary(0, 0, 0, 0), 0, errorCode, message);

}
