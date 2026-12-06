namespace Reviteer.RevitBridge.Features.NamedPipeServer;

/// <summary>Validates file paths received over the pipe (mirrors the desktop TrustedPathGuard syntax/reparse rules).</summary>
internal static class PipePathGuard
{
    public static void ValidateLocalPath(string path, string extension)
    {
        if (string.IsNullOrWhiteSpace(path)
            || !Path.IsPathFullyQualified(path)
            || path.StartsWith(@"\\", StringComparison.Ordinal)
            || path.StartsWith("//", StringComparison.Ordinal)
            || path.IndexOf(':', 2) >= 0
            || path.Split(['\\', '/']).Skip(1).Any(part => part == ".." || part.EndsWith(' ') || part.EndsWith('.'))
            || !string.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"A canonical local absolute {extension} path is required.");
        }

        RejectReparsePoints(path);
    }

    private static void RejectReparsePoints(string full)
    {
        var current = Path.GetPathRoot(full)!;
        var parts = full[current.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            current = Path.Combine(current, part);
            if (!File.Exists(current) && !Directory.Exists(current))
            {
                continue; // a missing leaf (e.g. output file not yet created) is allowed
            }

            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new ArgumentException("Reparse points are not allowed in bridge paths.");
            }
        }
    }
}
