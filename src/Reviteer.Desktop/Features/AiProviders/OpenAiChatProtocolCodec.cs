using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

internal static class OpenAiChatProtocolCodec
{
    public static Uri BuildChatCompletionsUri(string endpointBaseUrl)
    {
        var normalized = endpointBaseUrl.Trim().TrimEnd('/');
        return normalized.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? new Uri(normalized, UriKind.Absolute)
            : new Uri($"{normalized}/chat/completions", UriKind.Absolute);
    }

    public static string BuildChatRequestJson(AiChatCompletionRequest request)
    {
        var root = new JsonObject
        {
            ["model"] = request.ModelId,
            ["temperature"] = request.Temperature,
            ["max_tokens"] = Math.Clamp(request.MaxOutputTokens, 16, 16_384)
        };

        var messagesArray = new JsonArray();
        foreach (var message in request.Messages)
        {
            var msgObj = new JsonObject
            {
                ["role"] = message.Role switch
                {
                    AiMessageRole.System => "system",
                    AiMessageRole.User => "user",
                    AiMessageRole.Assistant => "assistant",
                    AiMessageRole.Tool => "tool",
                    _ => "user"
                }
            };

            if (message.Content is not null)
            {
                msgObj["content"] = message.Content;
            }
            else if (message.Role == AiMessageRole.Assistant && message.ToolCalls is { Count: > 0 })
            {
                msgObj["content"] = null;
            }

            if (message.Role == AiMessageRole.Tool)
            {
                if (!string.IsNullOrWhiteSpace(message.ToolCallId))
                {
                    msgObj["tool_call_id"] = message.ToolCallId;
                }

                if (!string.IsNullOrWhiteSpace(message.ToolName))
                {
                    msgObj["name"] = message.ToolName;
                }
            }

            if (message.ToolCalls is { Count: > 0 })
            {
                var callsArray = new JsonArray();
                foreach (var call in message.ToolCalls)
                {
                    callsArray.Add(new JsonObject
                    {
                        ["id"] = call.CallId,
                        ["type"] = "function",
                        ["function"] = new JsonObject
                        {
                            ["name"] = call.ToolName,
                            ["arguments"] = call.ArgumentsJson
                        }
                    });
                }

                msgObj["tool_calls"] = callsArray;
            }

            messagesArray.Add(msgObj);
        }

        root["messages"] = messagesArray;

        if (request.Tools is { Count: > 0 })
        {
            var toolsArray = new JsonArray();
            foreach (var tool in request.Tools)
            {
                toolsArray.Add(new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = tool.Name,
                        ["description"] = tool.Description,
                        ["parameters"] = JsonNode.Parse(tool.ParametersSchema.GetRawText())
                    }
                });
            }

            root["tools"] = toolsArray;
            root["tool_choice"] = BuildToolChoiceNode(request.ToolChoice);
        }

        if (request.ResponseFormat == AiResponseFormatKind.JsonObject)
        {
            root["response_format"] = new JsonObject { ["type"] = "json_object" };
        }

        return root.ToJsonString();
    }

    public static AiChatCompletionResult ParseChatCompletionResponse(
        string responseBody,
        long latencyMs,
        string? secretToScrub)
    {
        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            var root = doc.RootElement;
            if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            {
                return FailureResult(AiProviderErrorCode.MalformedResponse, "Provider response contained no choices.", latencyMs);
            }

            var firstChoice = choices[0];
            if (!firstChoice.TryGetProperty("message", out var messageEl) || messageEl.ValueKind != JsonValueKind.Object)
            {
                return FailureResult(AiProviderErrorCode.MalformedResponse, "Provider response choice missed a message object.", latencyMs);
            }

            var content = messageEl.TryGetProperty("content", out var contentEl) && contentEl.ValueKind == JsonValueKind.String
                ? contentEl.GetString()
                : null;

            List<AiToolCall>? toolCalls = null;
            if (messageEl.TryGetProperty("tool_calls", out var callsEl) && callsEl.ValueKind == JsonValueKind.Array)
            {
                toolCalls = new List<AiToolCall>(callsEl.GetArrayLength());
                foreach (var callEl in callsEl.EnumerateArray())
                {
                    var callId = callEl.TryGetProperty("id", out var idEl)
                        ? idEl.GetString() ?? Guid.NewGuid().ToString("N")
                        : Guid.NewGuid().ToString("N");
                    if (!callEl.TryGetProperty("function", out var fnEl) || fnEl.ValueKind != JsonValueKind.Object)
                    {
                        return FailureResult(AiProviderErrorCode.MalformedResponse, "Provider tool_call entry missed function metadata.", latencyMs);
                    }

                    var fnName = fnEl.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
                    if (string.IsNullOrWhiteSpace(fnName))
                    {
                        return FailureResult(AiProviderErrorCode.MalformedResponse, "Provider tool_call entry missed function name.", latencyMs);
                    }

                    var fnArgs = fnEl.TryGetProperty("arguments", out var argsEl) && argsEl.ValueKind == JsonValueKind.String
                        ? argsEl.GetString() ?? "{}"
                        : "{}";
                    toolCalls.Add(new AiToolCall(callId, fnName, fnArgs));
                }
            }

            var finishReason = firstChoice.TryGetProperty("finish_reason", out var finishEl) && finishEl.ValueKind == JsonValueKind.String
                ? finishEl.GetString() ?? "stop"
                : "stop";

            var resolvedModel = root.TryGetProperty("model", out var modelEl) && modelEl.ValueKind == JsonValueKind.String
                ? modelEl.GetString()
                : null;

            return new AiChatCompletionResult(
                Succeeded: true,
                Message: new AiChatMessage(AiMessageRole.Assistant, content, toolCalls),
                FinishReason: finishReason,
                Usage: ParseUsage(root),
                ErrorCode: AiProviderErrorCode.None,
                ErrorMessage: null,
                ResolvedModelId: resolvedModel,
                LatencyMs: latencyMs);
        }
        catch (JsonException ex)
        {
            return FailureResult(
                AiProviderErrorCode.MalformedResponse,
                $"Malformed provider JSON response: {AiCredentialRedactorHelper.SafeMessage(ex.Message, secretToScrub)}",
                latencyMs);
        }
    }

    public static (AiProviderErrorCode Code, string Message) ClassifyHttpError(
        HttpStatusCode statusCode,
        string responseBody,
        string? secretToScrub)
    {
        var providerMessage = ExtractProviderErrorMessage(responseBody, secretToScrub);
        return statusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                (AiProviderErrorCode.InvalidApiKey, "Provider rejected the API key. Check or rotate your key."),
            HttpStatusCode.PaymentRequired =>
                (AiProviderErrorCode.QuotaExhausted, "Provider account balance or quota is exhausted."),
            HttpStatusCode.TooManyRequests =>
                (AiProviderErrorCode.RateLimited, string.IsNullOrWhiteSpace(providerMessage) ? "Provider rate limit reached." : providerMessage),
            HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity when IsToolUnsupportedHint(providerMessage) =>
                (AiProviderErrorCode.ToolCallingUnsupported, providerMessage),
            HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity =>
                (AiProviderErrorCode.ValidationError, string.IsNullOrWhiteSpace(providerMessage) ? "Provider rejected the request payload." : providerMessage),
            _ => (AiProviderErrorCode.NetworkError, string.IsNullOrWhiteSpace(providerMessage) ? $"Provider returned HTTP {(int)statusCode}." : providerMessage)
        };
    }

    public static AiChatCompletionResult FailureResult(AiProviderErrorCode code, string message, long latencyMs = 0) =>
        new(
            Succeeded: false,
            Message: null,
            FinishReason: "error",
            Usage: new AiTokenUsageSummary(0, 0, 0, 0),
            ErrorCode: code,
            ErrorMessage: message,
            LatencyMs: latencyMs);

    private static JsonNode BuildToolChoiceNode(string? toolChoice)
    {
        if (string.IsNullOrWhiteSpace(toolChoice) || string.Equals(toolChoice, "auto", StringComparison.OrdinalIgnoreCase))
        {
            return JsonValue.Create("auto")!;
        }

        if (string.Equals(toolChoice, "none", StringComparison.OrdinalIgnoreCase)
            || string.Equals(toolChoice, "required", StringComparison.OrdinalIgnoreCase))
        {
            return JsonValue.Create(toolChoice.ToLowerInvariant())!;
        }

        return new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = toolChoice }
        };
    }

    internal static AiTokenUsageSummary ParseUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usage", out var usageEl) || usageEl.ValueKind != JsonValueKind.Object)
        {
            return new AiTokenUsageSummary(0, 0, 0, 0);
        }

        var prompt = TryGetInt(usageEl, "prompt_tokens");
        var completion = TryGetInt(usageEl, "completion_tokens");
        var total = TryGetInt(usageEl, "total_tokens");
        if (total == 0 && (prompt > 0 || completion > 0))
        {
            total = prompt + completion;
        }

        var cached = TryGetInt(usageEl, "prompt_cache_hit_tokens");
        if (cached == 0 && usageEl.TryGetProperty("prompt_tokens_details", out var details) && details.ValueKind == JsonValueKind.Object)
        {
            cached = TryGetInt(details, "cached_tokens");
        }

        return new AiTokenUsageSummary(prompt, completion, total, cached);
    }

    private static int TryGetInt(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var value)
            ? value
            : 0;

    private static bool IsToolUnsupportedHint(string message) =>
        message.Contains("tool", StringComparison.OrdinalIgnoreCase)
        || message.Contains("function", StringComparison.OrdinalIgnoreCase);

    private static string ExtractProviderErrorMessage(string responseBody, string? secretToScrub)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
        {
            return string.Empty;
        }

        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            if (doc.RootElement.TryGetProperty("error", out var errorEl))
            {
                if (errorEl.ValueKind == JsonValueKind.Object
                    && errorEl.TryGetProperty("message", out var msgEl)
                    && msgEl.ValueKind == JsonValueKind.String)
                {
                    return AiCredentialRedactorHelper.SafeMessage(msgEl.GetString(), secretToScrub);
                }

                if (errorEl.ValueKind == JsonValueKind.String)
                {
                    return AiCredentialRedactorHelper.SafeMessage(errorEl.GetString(), secretToScrub);
                }
            }
        }
        catch (JsonException)
        {
            // Fall back to sanitized snippet.
        }

        return AiCredentialRedactorHelper.SafeMessage(responseBody, secretToScrub);
    }
}
