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
            while (await reader.ReadLineAsync(deadline.Token).ConfigureAwait(false) is { } line)
            {
                if (!line.StartsWith("data:", StringComparison.Ordinal))
                    continue;

                var data = line[5..].Trim();
                if (data == "[DONE]")
                {
                    PublishPending(pending, onQuestion, context.ApiKey);
                    return new AiChatCompletionResult(true, new AiChatMessage(AiMessageRole.Assistant), "stop", usage);
                }

                using var frame = JsonDocument.Parse(data);
                var root = frame.RootElement;
                if (root.TryGetProperty("usage", out var usageObject) && usageObject.ValueKind == JsonValueKind.Object)
                    usage = OpenAiChatProtocolCodec.ParseUsage(root);

                if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0 ||
                    !choices[0].TryGetProperty("delta", out var delta) ||
                    !delta.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.String)
                    continue;

                foreach (var character in content.GetString()!)
                {
                    if (character == '\n')
                        PublishPending(pending, onQuestion, context.ApiKey);
                    else if (pending.Length < 32768)
                        pending.Append(character);
                    else
                        throw new JsonException("Question exceeds the supported size.");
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
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return OpenAiChatProtocolCodec.FailureResult(AiProviderErrorCode.ValidationError, "Provider returned an invalid question stream.");
        }
    }

    private static void PublishPending(StringBuilder pending, Action<string> onQuestion, string? key)
    {
        var line = pending.ToString().Trim();
        pending.Clear();
        if (line.Length > 0)
            onQuestion(AiCredentialProtector.Redact(line, key));
    }
}
