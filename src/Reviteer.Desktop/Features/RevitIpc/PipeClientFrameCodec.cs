using System.Buffers;
using System.Buffers.Binary;
using System.Text.Json;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.RevitIpc;

internal static class PipeClientFrameCodec
{
    private const int HeaderSize = sizeof(int);
    private const int MaxIdentifierLength = 128;

    public static async Task WriteRequestAsync(
        Stream stream,
        IpcRequestEnvelope request,
        int maxPayloadBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var payloadBytes = JsonSerializer.SerializeToUtf8Bytes(request, ReviteerJsonContext.Default.IpcRequestEnvelope);
        if (payloadBytes.Length == 0 || payloadBytes.Length > maxPayloadBytes)
        {
            throw new InvalidDataException(
                $"Outgoing IPC frame length {payloadBytes.Length} bytes violates configured limit (1..{maxPayloadBytes}).");
        }

        var frameLength = HeaderSize + payloadBytes.Length;
        var rentedBuffer = ArrayPool<byte>.Shared.Rent(frameLength);
        try
        {
            BinaryPrimitives.WriteInt32LittleEndian(rentedBuffer.AsSpan(0, HeaderSize), payloadBytes.Length);
            payloadBytes.CopyTo(rentedBuffer.AsSpan(HeaderSize));

            await stream.WriteAsync(rentedBuffer.AsMemory(0, frameLength), cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rentedBuffer, clearArray: true);
        }
    }

    public static async Task<IpcResponseEnvelope> ReadResponseAsync(
        Stream stream,
        int maxPayloadBytes,
        CancellationToken cancellationToken)
    {
        var header = new byte[HeaderSize];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);

        var payloadLength = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (payloadLength <= 0 || payloadLength > maxPayloadBytes)
        {
            throw new InvalidDataException(
                $"Incoming IPC frame length {payloadLength} bytes violates configured limit (1..{maxPayloadBytes}).");
        }

        var rentedBuffer = ArrayPool<byte>.Shared.Rent(payloadLength);
        try
        {
            await stream.ReadExactlyAsync(rentedBuffer.AsMemory(0, payloadLength), cancellationToken).ConfigureAwait(false);

            var envelope = JsonSerializer.Deserialize(
                rentedBuffer.AsSpan(0, payloadLength),
                ReviteerJsonContext.Default.IpcResponseEnvelope);

            if (envelope is null || string.IsNullOrWhiteSpace(envelope.Id) || envelope.Id.Length > MaxIdentifierLength)
            {
                throw new InvalidDataException("IPC response envelope is null or has an invalid 'id'.");
            }

            return envelope;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rentedBuffer, clearArray: true);
        }
    }
}
