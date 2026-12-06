using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed partial class OpenAiCompatibleProviderClient
{
    internal async Task<AiChatCompletionResult> StreamQuestionsAsync(
        AiChatCompletionRequest request,
        AiProviderExecutionContext context,
        Action<string> onQuestion,
        CancellationToken cancellationToken)
    {
        if (context.CustodyMode != CredentialCustodyMode.UserDpapi || string.IsNullOrWhiteSpace(context.ApiKey))
            return OpenAiChatProtocolCodec.FailureResult(AiProviderErrorCode.InvalidApiKey, "A personal provider key is required.");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(requestTimeout);
        var body = JsonNode.Parse(OpenAiChatProtocolCodec.BuildChatRequestJson(request))!.AsObject();
        body["stream"] = true;
        body["stream_options"] = new JsonObject { ["include_usage"] = true };

        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post,
                OpenAiChatProtocolCodec.BuildChatCompletionsUri(context.EndpointBaseUrl))
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
            };
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", context.ApiKey);
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            using var response = await httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var error = OpenAiChatProtocolCodec.ClassifyHttpError(response.StatusCode, "", context.ApiKey);
                return OpenAiChatProtocolCodec.FailureResult(error.Code, error.Message);
            }

            await using var bytes = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            using var reader = new StreamReader(bytes);
            var pending = new StringBuilder();
            var usage = new AiTokenUsageSummary(0, 0, 0, 0);
            var publishedQuestionCount = 0;
            var finishReason = "stop";
            while (await reader.ReadLineAsync(deadline.Token).ConfigureAwait(false) is { } line)
            {
                if (!line.StartsWith("data:", StringComparison.Ordinal))
                    continue;

                var data = line[5..].Trim();
                if (data == "[DONE]")
                {
                    publishedQuestionCount += PublishPending(pending, onQuestion, context.ApiKey, final: true);
                    if (finishReason.Equals("length", StringComparison.OrdinalIgnoreCase))
                        return OpenAiChatProtocolCodec.FailureResult(AiProviderErrorCode.IncompleteResponse, "Provider question stream reached its output limit.");
                    if (finishReason.Equals("content_filter", StringComparison.OrdinalIgnoreCase) || finishReason.Equals("safety", StringComparison.OrdinalIgnoreCase))
                        return OpenAiChatProtocolCodec.FailureResult(AiProviderErrorCode.ProviderContentFiltered, "Provider withheld the question stream due to its content policy.");
                    // An empty stream is the model's valid "no new questions" answer; the host continues to the local plan.
                    return new AiChatCompletionResult(true,
                        new AiChatMessage(AiMessageRole.Assistant, publishedQuestionCount == 0 ? "no new questions" : "streamed questions"),
                        finishReason, usage);
                }

                using var frame = JsonDocument.Parse(data);
                var root = frame.RootElement;
                if (root.TryGetProperty("usage", out var usageObject) && usageObject.ValueKind == JsonValueKind.Object)
                    usage = OpenAiChatProtocolCodec.ParseUsage(root);

                if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                    continue;

                var choice = choices[0];
                if (choice.TryGetProperty("finish_reason", out var finish) && finish.ValueKind == JsonValueKind.String && finish.GetString() is { Length: > 0 } finishValue)
                    finishReason = finishValue;
                if (!choice.TryGetProperty("delta", out var delta) || delta.ValueKind != JsonValueKind.Object)
                    continue;
                if (delta.TryGetProperty("tool_calls", out var toolCalls) && toolCalls.ValueKind == JsonValueKind.Array && toolCalls.GetArrayLength() > 0)
                    return OpenAiChatProtocolCodec.FailureResult(AiProviderErrorCode.ToolBlocked, "Question streaming cannot execute provider-requested tools.");
                if (!delta.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.String)
                    continue;

                foreach (var character in content.GetString()!)
                {
                    if (pending.Length >= 32768)
                        throw new JsonException("Question exceeds the supported size.");
                    pending.Append(character);
                    if (character == '\n')
                        publishedQuestionCount += PublishPending(pending, onQuestion, context.ApiKey, final: false);
                }
            }

            return OpenAiChatProtocolCodec.FailureResult(AiProviderErrorCode.NetworkError, "Question stream ended before completion.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return OpenAiChatProtocolCodec.FailureResult(AiProviderErrorCode.Timeout, "Question stream timed out.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return OpenAiChatProtocolCodec.FailureResult(AiProviderErrorCode.NetworkError, "Question stream disconnected.");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            // Keep the parse detail (our own validation text, never provider content) so the trace explains the failure.
            return OpenAiChatProtocolCodec.FailureResult(AiProviderErrorCode.ValidationError,
                $"Provider returned an invalid question stream ({AiCredentialProtector.Redact(ex.Message, context.ApiKey)}).");
        }
    }

    /// <summary>
    /// Publishes every complete JSON object buffered so far. Pretty-printed objects and Markdown code fences stay
    /// buffered until the object completes; at the end of the stream any leftover text is published so the tolerant
    /// extractor reports the real parse error.
    /// </summary>
    private static int PublishPending(StringBuilder pending, Action<string> onQuestion, string? key, bool final)
    {
        var published = 0;
        var buffer = pending.ToString();
        pending.Clear();
        while (true)
        {
            buffer = StripFenceLines(buffer);
            if (buffer.Length == 0)
                return published;

            if (ConversionQuestionSession.TryExtractFirstJsonObject(buffer, out var json, out var consumed))
            {
                onQuestion(AiCredentialProtector.Redact(json, key));
                published++;
                buffer = buffer[consumed..];
                continue;
            }

            if (final)
            {
                onQuestion(AiCredentialProtector.Redact(buffer, key));
                published++;
            }
            else if (buffer.IndexOf('{') >= 0)
            {
                pending.Append(buffer);
                if (!buffer.EndsWith('\n'))
                    pending.Append('\n');
            }
            return published;
        }
    }

    private static string StripFenceLines(string buffer)
    {
        var lines = buffer.Split('\n');
        var kept = lines.Where(line => !line.TrimStart().StartsWith("```", StringComparison.Ordinal));
        return string.Join('\n', kept).Trim();
    }
}
