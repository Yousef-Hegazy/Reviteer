using System.Text.Json;
using System.Text.Json.Nodes;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.ScopedMcp;

/// <summary>
/// Scoped local MCP JSON-RPC 2.0 dispatcher exposing only allowlisted Reviteer build and QA tools.
/// </summary>
public sealed class McpJsonRpcServer(ScopedMcpToolHost toolHost)
{
    private const string ProtocolVersion = "2024-11-05";
    internal const int MaxLineLength = 1024 * 1024;

    public async Task RunAsync(TextReader input, TextWriter output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);

        while (!cancellationToken.IsCancellationRequested)
        {
            var line = await input.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            string? response;
            if (line.Length > MaxLineLength)
            {
                response = SerializeError(null, -32600, "Invalid Request: line too long.");
            }
            else
            {
                try
                {
                    response = await ProcessLineAsync(line, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception)
                {
                    // One malformed or failing message must not kill the tool server.
                    response = SerializeError(null, -32603, "Internal error.");
                }
            }

            if (response is not null)
            {
                await output.WriteLineAsync(response.AsMemory(), cancellationToken).ConfigureAwait(false);
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public async Task<string?> ProcessLineAsync(string rawJson, CancellationToken cancellationToken = default)
    {
        JsonObject? root;
        try
        {
            root = JsonNode.Parse(rawJson) as JsonObject;
        }
        catch (JsonException)
        {
            return SerializeError(null, -32700, "Parse error.");
        }

        if (root is null)
        {
            return SerializeError(null, -32600, "Invalid Request.");
        }

        var idNode = root["id"] is JsonValue { } idValue
            && idValue.GetValueKind() is JsonValueKind.String or JsonValueKind.Number
            ? root["id"]!.DeepClone()
            : null;
        var method = StringOrNull(root["method"]);
        if (string.IsNullOrWhiteSpace(method))
        {
            return idNode is null ? null : SerializeError(idNode, -32600, "Invalid Request: missing method.");
        }

        if (string.Equals(method, "notifications/initialized", StringComparison.Ordinal))
        {
            return null;
        }

        if (idNode is null)
        {
            return null;
        }

        return method switch
        {
            "initialize" => SerializeResult(idNode, new JsonObject
            {
                ["protocolVersion"] = ProtocolVersion,
                ["capabilities"] = new JsonObject
                {
                    ["tools"] = new JsonObject { ["listChanged"] = false }
                },
                ["serverInfo"] = new JsonObject
                {
                    ["name"] = "reviteer-local-mcp",
                    ["version"] = "1.0.0"
                }
            }),
            "ping" => SerializeResult(idNode, new JsonObject()),
            "tools/list" => HandleToolsList(idNode),
            "tools/call" => await HandleToolsCallAsync(idNode, root["params"] as JsonObject, cancellationToken).ConfigureAwait(false),
            _ => SerializeError(idNode, -32601, $"Method '{ScopedMcpInputGuard.SanitizeText(method, 64)}' is not supported.")
        };
    }

    private string HandleToolsList(JsonNode idNode)
    {
        var toolsArray = new JsonArray();
        foreach (var descriptor in toolHost.ListTools())
        {
            toolsArray.Add(new JsonObject
            {
                ["name"] = descriptor.Name,
                ["description"] = descriptor.Description,
                ["annotations"] = new JsonObject
                {
                    ["readOnlyHint"] = !descriptor.IsMutation,
                    ["destructiveHint"] = false,
                    ["idempotentHint"] = true,
                    ["requiresUserApproval"] = descriptor.RequiresUserApproval
                }
            });
        }

        return SerializeResult(idNode, new JsonObject { ["tools"] = toolsArray });
    }

    private async Task<string> HandleToolsCallAsync(
        JsonNode idNode,
        JsonObject? parameters,
        CancellationToken cancellationToken)
    {
        var toolName = StringOrNull(parameters?["name"]);
        if (string.IsNullOrWhiteSpace(toolName))
        {
            return SerializeError(idNode, -32602, "Invalid params: 'name' is required.");
        }

        var argumentsNode = parameters?["arguments"];
        var argumentsJson = argumentsNode?.ToJsonString();
        var idempotencyKey = StringOrNull(parameters?["idempotencyKey"]);

        var result = await toolHost.InvokeAsync(
            new McpToolCallRequest(toolName, argumentsJson, idempotencyKey),
            cancellationToken).ConfigureAwait(false);

        var text = result.Ok
            ? (result.PayloadJson ?? "{}")
            : JsonSerializer.Serialize(new
            {
                errorCode = result.ErrorCode,
                errorMessage = result.ErrorMessage
            });

        var payload = new JsonObject
        {
            ["content"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = text
                }
            },
            ["isError"] = !result.Ok
        };

        if (result.Ok && !string.IsNullOrWhiteSpace(result.PayloadJson))
        {
            payload["structuredContent"] = JsonNode.Parse(result.PayloadJson);
        }

        return SerializeResult(idNode, payload);
    }

    private static string? StringOrNull(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    private static string SerializeResult(JsonNode idNode, JsonObject result) =>
        new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = idNode,
            ["result"] = result
        }.ToJsonString();

    private static string SerializeError(JsonNode? idNode, int code, string message) =>
        new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = idNode,
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message
            }
        }.ToJsonString();
}
