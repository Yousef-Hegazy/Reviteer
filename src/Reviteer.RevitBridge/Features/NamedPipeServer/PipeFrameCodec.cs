using System.Buffers;
using System.Buffers.Binary;
using System.Text.Json;
using Reviteer.Contracts;

namespace Reviteer.RevitBridge.Features.NamedPipeServer;

internal static class PipeFrameCodec
{
    private const int HeaderSize = sizeof(int);
    private const int MaxIdentifierLength = 128;

    public static async Task<IpcRequestEnvelope?> ReadRequestAsync(
        Stream stream,
        int maxPayloadBytes,
        CancellationToken cancellationToken)
    {
        var header = new byte[HeaderSize];
        var bytesRead = 0;

        while (bytesRead < HeaderSize)
        {
            var read = await stream.ReadAsync(
                header.AsMemory(bytesRead, HeaderSize - bytesRead),
                cancellationToken).ConfigureAwait(false);

            if (read == 0)
            {
                if (bytesRead == 0)
                {
                    return null;
                }

                throw new EndOfStreamException("Unexpected end of stream while reading IPC frame header.");
            }

            bytesRead += read;
        }

        var payloadLength = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (payloadLength <= 0 || payloadLength > maxPayloadBytes)
        {
            throw new InvalidDataException(
                $"IPC frame length {payloadLength} bytes violates configured limit (1..{maxPayloadBytes}).");
        }

        var rentedBuffer = ArrayPool<byte>.Shared.Rent(payloadLength);
        try
        {
            await stream.ReadExactlyAsync(rentedBuffer.AsMemory(0, payloadLength), cancellationToken).ConfigureAwait(false);

            var envelope = JsonSerializer.Deserialize(
                rentedBuffer.AsSpan(0, payloadLength),
                ReviteerJsonContext.Default.IpcRequestEnvelope);

            ValidateRequestEnvelope(envelope);
            return envelope!;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rentedBuffer, clearArray: true);
        }
    }

    public static async Task WriteResponseAsync(
        Stream stream,
        IpcResponseEnvelope response,
        int maxPayloadBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);

        var payloadBytes = JsonSerializer.SerializeToUtf8Bytes(response, ReviteerJsonContext.Default.IpcResponseEnvelope);
        if (payloadBytes.Length == 0 || payloadBytes.Length > maxPayloadBytes)
        {
            throw new InvalidDataException(
                $"Outgoing IPC frame length {payloadBytes.Length} bytes exceeds limit ({maxPayloadBytes}).");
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

    private static void ValidateRequestEnvelope(IpcRequestEnvelope? envelope)
    {
        if (envelope is null)
        {
            throw new InvalidDataException("IPC request envelope cannot be null.");
        }

        if (string.IsNullOrWhiteSpace(envelope.Id) || envelope.Id.Length > MaxIdentifierLength)
        {
            throw new InvalidDataException("IPC request envelope 'id' is missing or exceeds 128 characters.");
        }

        if (string.IsNullOrWhiteSpace(envelope.Method) || envelope.Method.Length > MaxIdentifierLength)
        {
            throw new InvalidDataException("IPC request envelope 'method' is missing or exceeds 128 characters.");
        }
    }
}
