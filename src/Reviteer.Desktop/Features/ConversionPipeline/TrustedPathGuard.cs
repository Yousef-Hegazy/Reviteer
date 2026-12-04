namespace Reviteer.Desktop.Features.ConversionPipeline;

public enum PipelineFileRole { Cad, Profile, Template, Output, State, Pdf, ProfileWrite }

/// <summary>Validates untrusted paths against roots registered by the native host.</summary>
public sealed class TrustedPathGuard
{
    private readonly Dictionary<PipelineFileRole, string[]> roots;
    private readonly object gate = new();

    public TrustedPathGuard(IReadOnlyDictionary<PipelineFileRole, IEnumerable<string>> trustedRoots)
    {
        ArgumentNullException.ThrowIfNull(trustedRoots);
        roots = trustedRoots.ToDictionary(pair => pair.Key, pair => pair.Value.Select(ValidateRoot).ToArray());
    }

    // Only native host selection/configuration may call this method.
    public void RegisterRoot(PipelineFileRole role, string root)
    {
        var validated = ValidateRoot(root);
        lock (gate)
        {
            roots.TryGetValue(role, out var existing);
            roots[role] = (existing ?? []).Append(validated).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }

    public string Validate(string path, PipelineFileRole role)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        RejectUnsafeSyntax(path);
        var full = Path.GetFullPath(path);
        var extension = Path.GetExtension(full);
        var allowed = role switch
        {
            PipelineFileRole.Cad => extension.Equals(".dwg", StringComparison.OrdinalIgnoreCase) || extension.Equals(".dxf", StringComparison.OrdinalIgnoreCase),
            PipelineFileRole.Pdf => extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase),
            PipelineFileRole.Profile or PipelineFileRole.State => extension.Equals(".json", StringComparison.OrdinalIgnoreCase),
            PipelineFileRole.ProfileWrite => full.EndsWith(".reviteer-profile.json", StringComparison.OrdinalIgnoreCase),
            PipelineFileRole.Template => extension.Equals(".rte", StringComparison.OrdinalIgnoreCase),
            PipelineFileRole.Output => extension.Equals(".rvt", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
        string[] candidates;
        lock (gate) candidates = roots.GetValueOrDefault(role) ?? [];
        if (!allowed || !candidates.Any(root => IsWithin(full, root)))
            throw new UnauthorizedAccessException("Path is outside trusted roots or has an invalid extension.");
        RejectReparsePoints(full, role is PipelineFileRole.Output or PipelineFileRole.State or PipelineFileRole.ProfileWrite);
        return full;
    }

    private static string ValidateRoot(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        RejectUnsafeSyntax(root);
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException("Trusted root must exist.");
        RejectReparsePoints(full, false);
        return full;
    }

    private static bool IsWithin(string path, string root) =>
        path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static void RejectUnsafeSyntax(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            path.Split(['\\', '/']).Skip(1).Any(part => part == ".." || part.EndsWith(' ') || part.EndsWith('.')) || path.IndexOf(':', 2) >= 0)
            throw new UnauthorizedAccessException("Unsafe path syntax.");
    }

    private static void RejectReparsePoints(string full, bool allowMissingLeaf)
    {
        var current = Path.GetPathRoot(full)!;
        var parts = full[current.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index < parts.Length; index++)
        {
            current = Path.Combine(current, parts[index]);
            if (!File.Exists(current) && !Directory.Exists(current))
            {
                if (allowMissingLeaf && index == parts.Length - 1) return;
                throw new FileNotFoundException("Path component does not exist.", current);
            }
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException("Reparse points are not permitted in trusted paths.");
        }
    }
}
