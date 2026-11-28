using System.Diagnostics;

namespace Reviteer.Ingestion.Features.FallbackChain;

public enum ConverterKind { AutoCad, Oda }

public sealed record LocalConverter(ConverterKind Kind, string ExecutablePath);

/// <summary>Finds user-installed converters in priority order, without downloading or bundling them.</summary>
public sealed class LocalFallbackDetector
{
    private readonly IEnumerable<LocalConverter>? candidates;

    public LocalFallbackDetector(IEnumerable<LocalConverter>? candidates = null)
    {
        this.candidates = candidates;
    }

    public Task<IReadOnlyList<LocalConverter>> DetectAsync(CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<LocalConverter>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return (candidates ?? DefaultCandidates()).Where(c => File.Exists(c.ExecutablePath)).ToArray();
        }, cancellationToken);

    private static IEnumerable<LocalConverter> DefaultCandidates()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (string.IsNullOrWhiteSpace(programFiles)) yield break;
        var autodesk = Path.Combine(programFiles, "Autodesk");
        if (Directory.Exists(autodesk))
        {
            foreach (var directory in Directory.EnumerateDirectories(autodesk, "AutoCAD *").OrderDescending())
                yield return new(ConverterKind.AutoCad, Path.Combine(directory, "accoreconsole.exe"));
        }
        var oda = Path.Combine(programFiles, "ODA");
        if (Directory.Exists(oda))
        {
            foreach (var directory in Directory.EnumerateDirectories(oda, "ODAFileConverter*").OrderDescending())
                yield return new(ConverterKind.Oda, Path.Combine(directory, "ODAFileConverter.exe"));
        }
    }
}

public static class ConverterCommand
{
    public static ProcessStartInfo Create(LocalConverter converter, string inputDirectory, string outputDirectory, string scriptPath)
    {
        var info = new ProcessStartInfo(converter.ExecutablePath) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = inputDirectory };
        if (converter.Kind == ConverterKind.AutoCad)
        {
            info.ArgumentList.Add("/i");
            info.ArgumentList.Add(Path.Combine(inputDirectory, "input.dwg"));
            info.ArgumentList.Add("/s");
            info.ArgumentList.Add(scriptPath);
        }
        else
        {
            foreach (var argument in new[] { inputDirectory, outputDirectory, "ACAD2018", "DXF", "0", "1", "input.dwg" })
                info.ArgumentList.Add(argument);
        }
        return info;
    }
}
