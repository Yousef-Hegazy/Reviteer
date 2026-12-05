using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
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

            if (session.RequiresAdvancedReview || session.QuestionLimitReached)
                return QuestionFailure(request, AiProviderErrorCode.ValidationError, "Continue unresolved decisions in Advanced review.")
                    with
                { RequiresAdvancedReview = true };

            var tools = toolExecutor is ScopedMcpAiToolExecutor scopedExecutor
                ? BuildScopedMcpToolDefinitions(scopedExecutor.ToolHost)
                : [];
            var stream = tools.Count == 0 && questions.PreferStreaming && request.ProviderKind != AiProviderKind.ManagedDeepSeek &&
                ResolveClient(request.ProviderKind) is OpenAiCompatibleProviderClient;
            var messages = questions.BuildMessages(stream);
            var estimate = messages.Sum(message => Encoding.UTF8.GetByteCount(message.Content ?? "")) + 64;
            var maxOutput = Math.Clamp(request.MaxOutputTokens, 16, 16384);
            if (!session.CanDispatch(estimate, maxOutput, questions.InputTokenBudget, questions.OutputTokenBudget,
                Math.Clamp(questions.MaxAttempts, 1, 24)))
                return QuestionFailure(request, AiProviderErrorCode.QuotaExhausted, "Conversion question budget exhausted.");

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

            session.RecordUsage(questions.Locale, stream ? "stream" : "batch", result.Usage, estimate, result.Succeeded ? maxOutput : 0);
            if (!stream && result.Succeeded)
            {
                var buildStarted = result.ToolTraces.Any(t =>
                    t.Succeeded && t.ToolName is "reviteer.build.start" or "reviteer_build_start");
                if (!(buildStarted && string.IsNullOrWhiteSpace(result.Content)))
                {
                    try
                    {
                        PublishQuestions(questions, result.Content ?? "", incremental: false);
                    }
                    catch (JsonException ex)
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
            }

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

    private static void PublishQuestions(ConversionQuestionContext context, string payload, bool incremental)
    {
        foreach (var question in context.Session.Accept(payload, incremental, context.EvidenceIds))
            context.Progress?.Report(question);
    }

    internal static IReadOnlyList<AiToolDefinition> BuildScopedMcpToolDefinitions(ScopedMcpToolHost? host)
    {
        if (host is null)
            return [];

        var definitions = new List<AiToolDefinition>();
        foreach (var tool in host.ListTools())
        {
            if (tool.Name is "reviteer.build.status" or "reviteer.build.cancel" or "reviteer.qa.reopen")
                continue;

            var schemaJson = tool.Name switch
            {
                "reviteer.readiness.check" => """{"type":"object","properties":{},"additionalProperties":false}""",
                "reviteer.standards.list" => """{"type":"object","properties":{"maxItems":{"type":"integer"},"offset":{"type":"integer"}},"additionalProperties":false}""",
                "reviteer.standards.get" => """{"type":"object","properties":{"profileId":{"type":"string"},"maxLayerRules":{"type":"integer"},"offset":{"type":"integer"}},"required":["profileId"],"additionalProperties":false}""",
                "reviteer.preflight.get" => """{"type":"object","properties":{"fileScopeId":{"type":"string"},"expectedRevision":{"type":"integer"},"maxItems":{"type":"integer"},"offset":{"type":"integer"},"severityFilter":{"type":"string"}},"required":["fileScopeId"],"additionalProperties":false}""",
                "reviteer.mapping.propose" => """{"type":"object","properties":{"fileScopeId":{"type":"string"},"expectedRevision":{"type":"integer"},"expectedFingerprint":{"type":"string"},"proposals":{"type":"array","items":{"type":"object","properties":{"cadLayer":{"type":"string"},"elementId":{"type":"string"},"applyToLayer":{"type":"boolean"},"category":{"type":"string"},"family":{"type":"string"},"levelName":{"type":"string"},"heightMm":{"type":"number"},"sillMm":{"type":"number"},"rationale":{"type":"string"}},"required":["cadLayer","applyToLayer","category","family","levelName"]}}},"required":["fileScopeId","expectedRevision","expectedFingerprint","proposals"],"additionalProperties":false}""",
                "reviteer.mapping.apply" => """{"type":"object","properties":{"fileScopeId":{"type":"string"},"expectedRevision":{"type":"integer"},"expectedFingerprint":{"type":"string"},"idempotencyKey":{"type":"string"},"proposals":{"type":"array","items":{"type":"object","properties":{"cadLayer":{"type":"string"},"elementId":{"type":"string"},"applyToLayer":{"type":"boolean"},"category":{"type":"string"},"family":{"type":"string"},"levelName":{"type":"string"},"heightMm":{"type":"number"},"sillMm":{"type":"number"},"rationale":{"type":"string"}},"required":["cadLayer","applyToLayer","category","family","levelName"]}}},"required":["fileScopeId","expectedRevision","expectedFingerprint","proposals","idempotencyKey"],"additionalProperties":false}""",
                "reviteer.build.start" => """{"type":"object","properties":{"fileScopeId":{"type":"string"},"expectedRevision":{"type":"integer"},"expectedFingerprint":{"type":"string"},"approvalToken":{"type":"string"},"overwriteExisting":{"type":"boolean"},"allowPartialExport":{"type":"boolean"},"idempotencyKey":{"type":"string"}},"required":["fileScopeId","expectedRevision","expectedFingerprint","approvalToken"],"additionalProperties":false}""",
                "reviteer.build.status" => """{"type":"object","properties":{"jobScopeId":{"type":"string"}},"required":["jobScopeId"],"additionalProperties":false}""",
                "reviteer.build.cancel" => """{"type":"object","properties":{"jobScopeId":{"type":"string"}},"required":["jobScopeId"],"additionalProperties":false}""",
                "reviteer.qa.reopen" => """{"type":"object","properties":{"jobScopeId":{"type":"string"}},"required":["jobScopeId"],"additionalProperties":false}""",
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

    private static string TryAttachRefreshedApproval(string toolOutputJson, Func<long, string, string> refreshApproval)
    {
        try
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(toolOutputJson)?.AsObject();
            if (node is null
                || (node.TryGetPropertyValue("ok", out var okNode) && okNode is not null && !okNode.GetValue<bool>()))
            {
                return toolOutputJson;
            }

            if (node.TryGetPropertyValue("newRevision", out var revNode) && revNode is not null
                && node.TryGetPropertyValue("newFingerprint", out var fpNode) && fpNode is not null
                && revNode.GetValue<long>() is var newRev
                && fpNode.GetValue<string>() is { Length: > 0 } newFp)
            {
                node["updatedApprovalToken"] = refreshApproval(newRev, newFp);
                return node.ToJsonString();
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            // Return original tool output if not a mapping-apply payload.
        }
        return toolOutputJson;
    }
}
