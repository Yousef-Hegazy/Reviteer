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

            var stream = questions.PreferStreaming && request.ProviderKind != AiProviderKind.ManagedDeepSeek &&
                ResolveClient(request.ProviderKind) is OpenAiCompatibleProviderClient;
            var messages = questions.BuildMessages(stream);
            var estimate = messages.Sum(message => Encoding.UTF8.GetByteCount(message.Content ?? "")) + 64;
            var maxOutput = Math.Clamp(request.MaxOutputTokens, 16, 16384);
            if (!session.CanDispatch(estimate, maxOutput, questions.InputTokenBudget, questions.OutputTokenBudget,
                Math.Clamp(questions.MaxAttempts, 1, 24)))
                return QuestionFailure(request, AiProviderErrorCode.QuotaExhausted, "Conversion question budget exhausted.");

            var tools = toolExecutor is ScopedMcpAiToolExecutor scopedExecutor
                ? BuildScopedMcpToolDefinitions(scopedExecutor.ToolHost)
                : [];
            var before = session.GetAvailableQuestions().ToDictionary(question => question.Id);
            var result = await ExecuteCoreAsync(request with
            {
                Messages = messages,
                Tools = tools.Count > 0 ? tools : null,
                ResponseFormat = stream || tools.Count > 0 ? AiResponseFormatKind.Text : AiResponseFormatKind.JsonObject,
                MaxToolRounds = tools.Count > 0 ? 12 : 1,
                MaxOutputTokens = maxOutput,
                AttemptId = session.NextAttempt().ToString(CultureInfo.InvariantCulture)
            }, cancellationToken).ConfigureAwait(false);

            session.RecordUsage(questions.Locale, stream ? "stream" : "batch", result.Usage, estimate, maxOutput);
            if (!stream && result.Succeeded)
            {
                try
                {
                    PublishQuestions(questions, result.Content ?? "", incremental: false);
                }
                catch (JsonException)
                {
                    result = result with
                    {
                        Succeeded = false,
                        ErrorCode = AiProviderErrorCode.ValidationError,
                        ErrorMessage = "Provider returned invalid conversion questions.",
                        Telemetry = result.Telemetry with { Succeeded = false, ErrorCode = AiProviderErrorCode.ValidationError }
                    };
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
        if (questions is { PreferStreaming: true } && client is OpenAiCompatibleProviderClient native)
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
            var schemaJson = tool.Name switch
            {
                "reviteer.readiness.check" => """{"type":"object","properties":{},"additionalProperties":false}""",
                "reviteer.standards.get" => """{"type":"object","properties":{"profilePath":{"type":"string"}},"additionalProperties":false}""",
                "reviteer.preflight.get" => """{"type":"object","properties":{"sessionId":{"type":"string"}},"additionalProperties":false}""",
                "reviteer.mapping.propose" => """{"type":"object","properties":{"sessionId":{"type":"string"},"layerName":{"type":"string"},"targetCategory":{"type":"string"},"targetType":{"type":"string"}},"required":["layerName","targetCategory"],"additionalProperties":false}""",
                "reviteer.mapping.apply" => """{"type":"object","properties":{"sessionId":{"type":"string"},"approvalToken":{"type":"string"},"mappings":{"type":"array","items":{"type":"object"}}},"required":["mappings"],"additionalProperties":false}""",
                "reviteer.build.start" => """{"type":"object","properties":{"sessionId":{"type":"string"},"approvalToken":{"type":"string"},"outputPath":{"type":"string"}},"additionalProperties":false}""",
                "reviteer.build.status" => """{"type":"object","properties":{"buildId":{"type":"string"}},"additionalProperties":false}""",
                _ => """{"type":"object","properties":{},"additionalProperties":true}"""
            };

            using var doc = JsonDocument.Parse(schemaJson);
            definitions.Add(new AiToolDefinition(tool.Name, tool.Description, doc.RootElement.Clone()));
        }

        return definitions;
    }

    private static AiOrchestrationResult QuestionFailure(
        AiOrchestrationRequest request, AiProviderErrorCode errorCode, string message) =>
        BuildFailedOrchestration(request.JobId, request.ProviderKind, request.ProfileId, request.ModelId,
            AiProviderCatalog.GetCustodyMode(request.ProviderKind), null, [],
            new AiTokenUsageSummary(0, 0, 0, 0), 0, errorCode, message);
}
