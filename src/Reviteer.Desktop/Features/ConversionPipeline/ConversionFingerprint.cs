using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public sealed record FingerprintFileSignature(string Path, long Length, long LastWriteUtcTicks);

public sealed record ConversionFingerprintInput(
    bool ArabicCadNormalization,
    IReadOnlyList<CadFileCoordinationOverride>? CoordinationOverrides,
    bool RequireCoordinateAlignment,
    IReadOnlyList<FingerprintFileSignature> Signatures,
    IReadOnlyList<Tier1Override> Tier1,
    Tier2Override? Tier2,
    IReadOnlyList<Tier3Override> Tier3,
    IReadOnlyList<TextDispositionOverride>? TextDispositions,
    IReadOnlyList<string>? Excluded);

[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(ConversionFingerprintInput))]
internal sealed partial class ConversionFingerprintJsonContext : JsonSerializerContext;

public static class ConversionFingerprint
{
    public static string Compute(ConversionFingerprintInput input) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(input, ConversionFingerprintJsonContext.Default.ConversionFingerprintInput)));
}
