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

            if (questions.Phase != ConversionAiPhase.Questions)
                return await RunPhaseTurnAsync(request, questions, cancellationToken).ConfigureAwait(false);

            var tools = toolExecutor is ScopedMcpAiToolExecutor scopedExecutor
                ? BuildScopedMcpReadOnlyToolDefinitions(scopedExecutor.ToolHost)
                : [];
            var stream = tools.Count == 0 && questions.PreferStreaming && request.ProviderKind != AiProviderKind.ManagedDeepSeek &&
                ResolveClient(request.ProviderKind) is OpenAiCompatibleProviderClient;
            var messages = questions.BuildMessages(stream);
            var maxOutput = Math.Clamp(request.MaxOutputTokens, 16, 16384);

            var before = session.GetAvailableQuestions().ToDictionary(question => question.Id);
            var guidedRequest = request with
            {
                // deepseek-reasoner needs reasoning_content echoed through tool turns, which this loop does not carry.
                ModelId = GuidedModelId(request.ModelId),
                Messages = messages,
                Tools = tools.Count > 0 ? tools : null,
                ResponseFormat = stream || tools.Count > 0 ? AiResponseFormatKind.Text : AiResponseFormatKind.JsonObject,
                MaxToolRounds = tools.Count > 0 ? Math.Clamp(questions.MaxToolRounds ?? MaxInvestigationRounds, 1, MaxInvestigationRounds) : 1,
                MaxOutputTokens = maxOutput
            };
            var result = await RunGuidedTurnAsync(guidedRequest, questions, stream, maxOutput, cancellationToken)
                .ConfigureAwait(false);
            if (!result.Succeeded && IsRepairable(result) && !cancellationToken.IsCancellationRequested)
            {
                // One automatic repair attempt, still inside the shared dispatch cap (a refused dispatch just
                // surfaces the original failure).
                // The repair is one cheap JSON-only turn: no tools, so it cannot restart the investigation loop.
                var repair = await RunGuidedTurnAsync(guidedRequest with
                {
                    Messages = [.. messages, .. RepairMessages(result)],
                    Tools = null,
                    MaxToolRounds = 1,
                    ResponseFormat = stream ? AiResponseFormatKind.Text : AiResponseFormatKind.JsonObject
                }, questions, stream, maxOutput, cancellationToken).ConfigureAwait(false);
                result = repair.Succeeded || !IsLimitFailure(repair.ErrorCode)
                    ? repair with { Usage = AddUsage(result.Usage, repair.Usage) }
                    : result;
            }

            await RecordQuestionDiagnosticsAsync(request.JobId, request.AttemptId, questions, cancellationToken)
                .ConfigureAwait(false);
            return result with
            {
                Content = null,
                Questions = session.GetAvailableQuestions().Where(question =>
                    !before.TryGetValue(question.Id, out var previous) || !ReferenceEquals(previous, question)).ToArray()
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

    private async Task<AiOrchestrationResult> RunGuidedTurnAsync(
        AiOrchestrationRequest request,
        ConversionQuestionContext questions,
        bool stream,
        int maxOutput,
        CancellationToken cancellationToken)
    {
        var result = await ExecuteCoreAsync(request with
        {
            AttemptId = questions.Session.NextAttempt().ToString(CultureInfo.InvariantCulture)
        }, cancellationToken).ConfigureAwait(false);

        if (stream || !result.Succeeded || string.IsNullOrWhiteSpace(result.Content))
            return result;
        try
        {
            PublishQuestions(questions, result.Content, incremental: false);
            return result;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            var detail = result.Usage.CompletionTokens >= maxOutput
                ? $"response reached {maxOutput} output tokens: {ex.Message}"
                : ex.Message;
            return result with
            {
                Succeeded = false,
                ErrorCode = AiProviderErrorCode.ValidationError,
                ErrorMessage = $"Provider returned invalid conversion questions ({detail}).",
                Telemetry = result.Telemetry with { Succeeded = false, ErrorCode = AiProviderErrorCode.ValidationError }
            };
        }
    }

    internal static string GuidedModelId(string? modelId) =>
        string.Equals(modelId, AiProviderCatalog.DeepSeekReasonerModelId, StringComparison.OrdinalIgnoreCase)
            ? AiProviderCatalog.DefaultModelId
            : modelId ?? AiProviderCatalog.DefaultModelId;

    private static bool IsRepairable(AiOrchestrationResult result) =>
        result.ErrorCode is AiProviderErrorCode.MalformedResponse or AiProviderErrorCode.IncompleteResponse ||
        (result.ErrorCode == AiProviderErrorCode.ValidationError &&
            result.ErrorMessage?.StartsWith("Provider returned invalid conversion questions", StringComparison.Ordinal) == true);

    private static IEnumerable<AiChatMessage> RepairMessages(AiOrchestrationResult failed)
    {
        if (!string.IsNullOrWhiteSpace(failed.Content))
            yield return new AiChatMessage(AiMessageRole.Assistant, AiPayloadBudget.TruncateUtf8(failed.Content, 4096));
        yield return new AiChatMessage(AiMessageRole.User, RepairPrompt(failed.ErrorCode));
    }

    private static bool IsLimitFailure(AiProviderErrorCode code) => code is
        AiProviderErrorCode.AttemptLimitReached or AiProviderErrorCode.QuotaExhausted;

    private static string RepairPrompt(AiProviderErrorCode code) => code == AiProviderErrorCode.IncompleteResponse
        ? "Your previous reply was cut off. Reply again with a shorter, complete JSON object only, with no prose or code fences."
        : "Your previous reply was not valid. Reply again with ONLY the corrected JSON object in the requested schema, with no prose or code fences.";

    private static AiTokenUsageSummary AddUsage(AiTokenUsageSummary a, AiTokenUsageSummary b) => new(
        a.PromptTokens + b.PromptTokens, a.CompletionTokens + b.CompletionTokens,
        a.TotalTokens + b.TotalTokens, a.CachedPromptTokens + b.CachedPromptTokens);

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

    /// <summary>
    /// One model turn after the question stage: either the post-answer plan summary (read-only evidence tools, no new
    /// questions) or the post-build report (read-only build status). The reply is plain text returned in Content.
    /// </summary>
    private async Task<AiOrchestrationResult> RunPhaseTurnAsync(
        AiOrchestrationRequest request, ConversionQuestionContext questions, CancellationToken cancellationToken)
    {
        var tools = toolExecutor is ScopedMcpAiToolExecutor scopedExecutor
            ? BuildScopedMcpReadOnlyToolDefinitions(scopedExecutor.ToolHost, questions.Phase)
            : [];
        var maxOutput = Math.Clamp(request.MaxOutputTokens, 16, 2048);
        return await ExecuteCoreAsync(request with
        {
            ModelId = GuidedModelId(request.ModelId),
            Messages = ConversionPhaseMessages.Build(questions),
            Tools = tools.Count > 0 ? tools : null,
            ResponseFormat = AiResponseFormatKind.Text,
            MaxToolRounds = tools.Count > 0 ? 4 : 1,
            MaxOutputTokens = maxOutput,
            AttemptId = questions.Session.NextAttempt().ToString(CultureInfo.InvariantCulture)
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Keeps validated mapping.propose results so the host can bind them to the intent as an approvable plan.</summary>
    private static void CaptureMappingProposals(
        AiOrchestrationRequest request, AiToolCall call, AiToolExecutionOutcome outcome)
    {
        if (request.ConversionQuestions?.Proposals is not { } collector || !outcome.Succeeded ||
            string.IsNullOrWhiteSpace(outcome.Content) ||
            !string.Equals(call.ToolName.Replace('_', '.'), "reviteer.mapping.propose", StringComparison.Ordinal))
            return;
        try
        {
            if (JsonSerializer.Deserialize(outcome.Content, ReviteerJsonContext.Default.McpProposeMappingsResponse) is { } response)
                collector.Add(response);
        }
        catch (JsonException)
        {
            // A malformed tool payload is ignored; the model-facing result already flowed through the normal tool path.
        }
    }

    // Raw DWG/DXF upload is not attempted: DeepSeek cannot read DWG and a DXF export exceeds its input limit.
    // The model pulls slices through reviteer.drawing.* instead (docs/ai-response-diagnostics.md, "Why tools, not file upload").
    /// <summary>Investigation budget: the model may chain many small drawing.* reads before it asks (NFR-12 still caps tokens).</summary>
    internal const int MaxInvestigationRounds = 6;

    private static bool IsDrawingTool(string name) => name.StartsWith("reviteer.drawing.", StringComparison.Ordinal);

    /// <summary>drawing.layers repeats layers.summary with fewer facts, so the review does not get it.</summary>
    private static bool IsReviewDrawingTool(string name) => IsDrawingTool(name) && name != "reviteer.drawing.layers";

    // The review applies valid proposals for the model, so the model-facing text says so (the MCP tool itself never mutates).
    private const string ProposeToolDescription =
        "Record your mapping decisions: one entry per CAD layer (applyToLayer true) or element. Valid proposals are applied to the build plan; " +
        "rejected ones come back with a reason to fix and resend. Send all confident layers in one call. family is needed only for " +
        "Walls, Doors, Windows, Columns, Floors, Roofs, Shafts and Stairs (a family the profile binds); levelName defaults to the first " +
        "level and heightMm to 3000.";

    private const string DrawingToolSchema = """{"type":"object","properties":{"fileScopeId":{"type":"string"},"expectedRevision":{"type":"integer"},"layer":{"type":"string"},"kind":{"type":"string"},"pattern":{"type":"string"},"bboxMm":{"type":"array","items":{"type":"number"}},"x":{"type":"number"},"y":{"type":"number"},"radiusMm":{"type":"number"},"page":{"type":"integer"},"pageSize":{"type":"integer"}},"required":["fileScopeId"],"additionalProperties":false}""";

    internal static IReadOnlyList<AiToolDefinition> BuildScopedMcpReadOnlyToolDefinitions(
        ScopedMcpToolHost? host, ConversionAiPhase phase = ConversionAiPhase.Questions)
    {
        if (host is null)
            return [];

        var definitions = new List<AiToolDefinition>();
        foreach (var tool in host.ListTools())
        {
            var allowed = phase switch
            {
                ConversionAiPhase.PostBuild => tool.Name == "reviteer.build.status",
                // Revit readiness and the duplicate layer listers are left out: every tool is resent each round and costs tokens.
                ConversionAiPhase.PlanSummary => tool.Name is "reviteer.standards.list" or "reviteer.standards.get" or
                    "reviteer.preflight.get" or "reviteer.layers.summary" || IsReviewDrawingTool(tool.Name),
                _ => tool.Name is "reviteer.standards.list" or "reviteer.standards.get" or "reviteer.preflight.get" or
                    "reviteer.mapping.propose" or "reviteer.layers.summary" || IsReviewDrawingTool(tool.Name)
            };
            if (!allowed)
                continue;

            var schemaJson = tool.Name switch
            {
                "reviteer.readiness.check" => """{"type":"object","properties":{},"additionalProperties":false}""",
                "reviteer.standards.list" => """{"type":"object","properties":{"maxItems":{"type":"integer"},"offset":{"type":"integer"}},"additionalProperties":false}""",
                "reviteer.standards.get" => """{"type":"object","properties":{"profileId":{"type":"string"},"maxLayerRules":{"type":"integer"},"offset":{"type":"integer"}},"required":["profileId"],"additionalProperties":false}""",
                "reviteer.preflight.get" => """{"type":"object","properties":{"fileScopeId":{"type":"string"},"expectedRevision":{"type":"integer"},"maxItems":{"type":"integer"},"offset":{"type":"integer"},"severityFilter":{"type":"string"}},"required":["fileScopeId"],"additionalProperties":false}""",
                "reviteer.layers.summary" => """{"type":"object","properties":{"fileScopeId":{"type":"string"},"expectedRevision":{"type":"integer"},"maxItems":{"type":"integer"},"offset":{"type":"integer"}},"required":["fileScopeId"],"additionalProperties":false}""",
                "reviteer.layers.sample" => """{"type":"object","properties":{"fileScopeId":{"type":"string"},"layer":{"type":"string"},"kind":{"type":"string"},"n":{"type":"integer"},"expectedRevision":{"type":"integer"}},"required":["fileScopeId","layer"],"additionalProperties":false}""",
                "reviteer.drawing.overview" or "reviteer.drawing.layers" or "reviteer.drawing.entities" or "reviteer.drawing.texts" or
                    "reviteer.drawing.blocks" or "reviteer.drawing.nearby" or "reviteer.drawing.measure" => DrawingToolSchema,
                "reviteer.mapping.propose" => """{"type":"object","properties":{"fileScopeId":{"type":"string"},"expectedRevision":{"type":"integer"},"proposals":{"type":"array","items":{"type":"object","properties":{"cadLayer":{"type":"string"},"elementId":{"type":"string"},"applyToLayer":{"type":"boolean"},"category":{"type":"string","enum":["Walls","Doors","Windows","Columns","Floors","Roofs","Shafts","Stairs","Rooms","HeightAnnotations","TextNotes","Ignore"]},"family":{"type":"string"},"levelName":{"type":"string"},"heightMm":{"type":"number"},"sillMm":{"type":"number"},"rationale":{"type":"string"}},"required":["cadLayer","applyToLayer","category"]}}},"required":["fileScopeId","expectedRevision","proposals"],"additionalProperties":false}""",
                "reviteer.build.status" => """{"type":"object","properties":{"jobScopeId":{"type":"string"}},"required":["jobScopeId"],"additionalProperties":false}""",
                _ => """{"type":"object","properties":{},"additionalProperties":true}"""
            };

            using var doc = JsonDocument.Parse(schemaJson);
            definitions.Add(new AiToolDefinition(
                ScopedMcpAiToolExecutor.ToWireToolName(tool.Name),
                tool.Name == "reviteer.mapping.propose" ? ProposeToolDescription : tool.Description,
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
