using System.Text;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

/// <summary>Keeps AI tool results and the whole chat payload below the gateway body limit (131072 bytes).</summary>
public static class AiPayloadBudget
{
    public const int MaxToolResultBytes = 8 * 1024;
    public const int MaxPayloadBytes = 120 * 1024;
    private const string Marker = "\n[truncated]";

    public static string TruncateUtf8(string value, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(value) <= maxBytes) return value;
        var budget = maxBytes - Encoding.UTF8.GetByteCount(Marker);
        var length = 0;
        var bytes = 0;
        var i = 0;
        while (i < value.Length)
        {
            var step = char.IsSurrogatePair(value, i) ? 2 : 1;
            var size = Encoding.UTF8.GetByteCount(value.AsSpan(i, step));
            if (bytes + size > budget) break;
            bytes += size;
            i += step;
            length = i;
        }
        return value[..length] + Marker;
    }

    private static int ByteCount(AiChatMessage message) =>
        (message.Content is null ? 0 : Encoding.UTF8.GetByteCount(message.Content)) +
        (message.ToolCalls?.Sum(call => Encoding.UTF8.GetByteCount(call.ArgumentsJson) + 64) ?? 0) + 64;

    /// <summary>Replaces the oldest tool results with a stub until the payload fits. Returns false when it still cannot fit.</summary>
    public static bool Enforce(List<AiChatMessage> messages, int maxBytes = MaxPayloadBytes)
    {
        var total = messages.Sum(ByteCount);
        for (var i = 0; i < messages.Count && total > maxBytes; i++)
        {
            var message = messages[i];
            if (message.Role != AiMessageRole.Tool || message.Content is not { Length: > 64 }) continue;
            var before = ByteCount(message);
            var stub = message with { Content = "[tool result omitted to fit request size]" };
            messages[i] = stub;
            total += ByteCount(stub) - before;
        }
        return total <= maxBytes;
    }
}
