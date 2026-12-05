using System.Text;
using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.ConversionPipeline;
using Reviteer.Desktop.Features.Health;

namespace Reviteer.Desktop.Features.StandardsIpc;

public sealed record RevitTemplateItem(string Id, string Name, bool Selected);

public sealed class RevitTemplateLibrary(
    TrustedPathGuard guard,
    IReadOnlyList<string> installedRoots,
    string directory)
{
    private static readonly byte[] CompoundSignature = [0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1];
    private static readonly byte[] RevitStream = Encoding.Unicode.GetBytes("BasicFileInfo\0");
    private const long MaxTemplateBytes = 512L * 1024 * 1024;
    private string SelectionFile => Path.Combine(directory, "selection");
    private string ImportsDirectory => Path.Combine(directory, "imports");

    public async Task<RevitTemplateItem[]> ListAsync(CancellationToken token)
    {
        var paths = ListPaths();
        var selected = await FindSelectedAsync(paths, token).ConfigureAwait(false);
        return paths.Select((path, index) => new RevitTemplateItem(
            Id(path), Path.GetFileName(path), selected == path || selected is null && index == 0)).ToArray();
    }

    internal async Task<string?> SelectedPathAsync(CancellationToken token) =>
        await FindSelectedAsync(ListPaths(), token).ConfigureAwait(false);

    public async Task SelectAsync(string id, CancellationToken token)
    {
        if (!ListPaths().Any(path => Id(path) == id))
            throw new ArgumentException("Select a template from the library.");
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, Guid.NewGuid().ToString("N"));
        try
        {
            await File.WriteAllTextAsync(temporary, id, token).ConfigureAwait(false);
            File.Move(temporary, SelectionFile, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public async Task ImportAsync(string path, CancellationToken token)
    {
        var source = Path.GetFullPath(path);
        if (!string.Equals(Path.GetExtension(source), ".rte", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a Revit template (.rte).");
        guard.RegisterRoot(PipelineFileRole.Template, Path.GetDirectoryName(source)!);
        source = guard.Validate(source, PipelineFileRole.Template);

        Directory.CreateDirectory(ImportsDirectory);
        guard.RegisterRoot(PipelineFileRole.Template, ImportsDirectory);
        var target = Path.Combine(ImportsDirectory, Path.GetFileName(source));
        var temporary = Path.Combine(ImportsDirectory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true))
            {
                await ValidateAsync(input, token).ConfigureAwait(false);
                input.Position = 0;
                await using var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
                await input.CopyToAsync(output, token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, target);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static async Task ValidateAsync(FileStream stream, CancellationToken token)
    {
        if (stream.Length < 512 || stream.Length > MaxTemplateBytes)
            throw new InvalidDataException("Invalid Revit template file size.");
        var signature = new byte[CompoundSignature.Length];
        await stream.ReadExactlyAsync(signature, token).ConfigureAwait(false);
        if (!signature.AsSpan().SequenceEqual(CompoundSignature))
            throw new InvalidDataException("This file is not a Revit template.");

        var buffer = new byte[65536 + RevitStream.Length];
        var carry = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(carry, 65536), token).ConfigureAwait(false)) != 0)
        {
            var length = carry + read;
            if (buffer.AsSpan(0, length).IndexOf(RevitStream) >= 0)
                return;
            carry = Math.Min(length, RevitStream.Length - 1);
            buffer.AsSpan(length - carry, carry).CopyTo(buffer);
        }
        throw new InvalidDataException("The Revit file information stream is missing.");
    }

    private string[] ListPaths()
    {
        var roots = installedRoots;
        if (Directory.Exists(ImportsDirectory))
        {
            guard.RegisterRoot(PipelineFileRole.Template, ImportsDirectory);
            roots = [.. roots, ImportsDirectory];
        }
        return roots.Where(Directory.Exists)
            .SelectMany(root => Directory.EnumerateFiles(root, "*.rte", SearchOption.TopDirectoryOnly))
            .Select(path =>
            {
                try { return guard.Validate(path, PipelineFileRole.Template); }
                catch (IOException) { return null; }
                catch (UnauthorizedAccessException) { return null; }
            }).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(path => string.Equals(Path.GetFileName(path), "reviteer-starter-metric.rte", StringComparison.OrdinalIgnoreCase))
            .ThenBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private async Task<string?> FindSelectedAsync(string[] paths, CancellationToken token)
    {
        if (!File.Exists(SelectionFile))
            return null;
        var id = await File.ReadAllTextAsync(SelectionFile, token).ConfigureAwait(false);
        return Array.Find(paths, path => string.Equals(Id(path), id, StringComparison.Ordinal));
    }

    private static string Id(string path) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(path)));
}

public sealed class RevitTemplatesHandler(RevitTemplateLibrary library, NativeCadPicker picker) : IOrderedIpcRequestHandler
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public string Method => "standards.templates";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        using var data = JsonDocument.Parse(request.PayloadJson ?? "{}");
        var operation = data.RootElement.GetProperty("operation").GetString();
        switch (operation)
        {
            case "import":
                var candidate = await picker.PickTemplateAsync().ConfigureAwait(false);
                if (candidate is not null)
                    await library.ImportAsync(candidate, cancellationToken).ConfigureAwait(false);
                break;
            case "select":
                await library.SelectAsync(data.RootElement.GetProperty("id").GetString() ?? "", cancellationToken).ConfigureAwait(false);
                break;
            case "list":
                break;
            default:
                throw new ArgumentException("Unknown template operation.");
        }
        var items = await library.ListAsync(cancellationToken).ConfigureAwait(false);
        return new(request.Id, true, JsonSerializer.Serialize(items, Json));
    }
}
