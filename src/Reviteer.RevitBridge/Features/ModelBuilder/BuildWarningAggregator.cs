using System.Text.RegularExpressions;

namespace Reviteer.RevitBridge.Features.ModelBuilder;

/// <summary>
/// Aggregates repetitive build and skipped-element warnings into concise summaries
/// while preserving unique or low-volume diagnostics verbatim.
/// </summary>
public static partial class BuildWarningAggregator
{
    public const int DefaultMaxIndividualPerGroup = 5;

    public static IReadOnlyList<string> AggregateErrors(IEnumerable<string> errors)
        => Aggregate(errors, maxIndividualPerGroup: 1);

    public static IReadOnlyList<string> Aggregate(
        IEnumerable<string> warnings,
        int maxIndividualPerGroup = DefaultMaxIndividualPerGroup)
    {
        ArgumentNullException.ThrowIfNull(warnings);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxIndividualPerGroup);

        var items = new List<WarningItem>();
        var groupCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var groupExamples = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var groupLeadMessages = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var raw in warnings)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var message = raw.Trim();
            var (groupKey, sampleId, summaryTemplate) = Classify(message);
            items.Add(new WarningItem(message, groupKey));

            if (!groupCounts.TryGetValue(groupKey, out var count))
            {
                groupCounts[groupKey] = 1;
                groupExamples[groupKey] = sampleId is not null ? [sampleId] : [];
                groupLeadMessages[groupKey] = summaryTemplate;
            }
            else
            {
                groupCounts[groupKey] = count + 1;
                if (sampleId is not null && groupExamples[groupKey].Count < maxIndividualPerGroup)
                {
                    groupExamples[groupKey].Add(sampleId);
                }
            }
        }

        var result = new List<string>();
        var emittedExact = new HashSet<string>(StringComparer.Ordinal);
        var emittedGroups = new HashSet<string>(StringComparer.Ordinal);

        foreach (var item in items)
        {
            var count = groupCounts[item.GroupKey];
            if (count <= maxIndividualPerGroup)
            {
                if (emittedExact.Add(item.Message))
                {
                    result.Add(item.Message);
                }

                continue;
            }

            if (!emittedGroups.Add(item.GroupKey))
            {
                continue;
            }

            var samples = groupExamples[item.GroupKey];
            var lead = groupLeadMessages[item.GroupKey];
            var remaining = count - samples.Count;
            var sampleSuffix = samples.Count > 0
                ? remaining > 0
                    ? $" (examples: {string.Join(", ", samples)}, +{remaining} more)"
                    : $" (examples: {string.Join(", ", samples)})"
                : string.Empty;

            result.Add($"{lead} ({count} total){sampleSuffix}.");
        }

        return result;
    }

    /// <summary>
    /// Executes per-element creation inside an isolated scope callback, catching per-element
    /// failures and recording concise <c>[Pass] Skipped &lt;id&gt;: &lt;reason&gt;</c> warnings
    /// without aborting remaining elements in the pass.
    /// </summary>
    public static int ExecuteIsolatedPass<T>(
        ModelBuildPass pass,
        IEnumerable<T> elements,
        Func<T, bool> tryCreateElement,
        ICollection<string> warnings,
        CancellationToken cancellationToken = default) where T : notnull
    {
        ArgumentNullException.ThrowIfNull(elements);
        ArgumentNullException.ThrowIfNull(tryCreateElement);
        ArgumentNullException.ThrowIfNull(warnings);

        var createdCount = 0;
        foreach (var element in elements)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (tryCreateElement(element))
                {
                    createdCount++;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                warnings.Add(ElementNameResolver.FormatPassSkip(pass, element, ex.Message));
            }
        }

        return createdCount;
    }

    private static (string GroupKey, string? SampleId, string SummaryTemplate) Classify(string message)
    {
        var skipMatch = SkipMessageRegex().Match(message);
        if (skipMatch.Success)
        {
            var pass = skipMatch.Groups["pass"].Value;
            var id = skipMatch.Groups["id"].Value.Trim();
            var reason = skipMatch.Groups["reason"].Value.Trim();
            var normalizedReason = NormalizeReason(reason);
            return ($"SKIP|{pass}|{normalizedReason}", id, $"[{pass}] Skipped elements: {normalizedReason}");
        }

        var normalizedMessage = NormalizeNumbers(message).TrimEnd('.');
        return ($"MSG|{normalizedMessage}", null, normalizedMessage);
    }

    private static string NormalizeReason(string reason)
    {
        if (reason.StartsWith("Short curve", StringComparison.OrdinalIgnoreCase))
        {
            return "Short curve below Revit minimum tolerance";
        }

        if (reason.StartsWith("Duplicate/overlapping wall segment", StringComparison.OrdinalIgnoreCase))
        {
            return "Duplicate/overlapping wall segment";
        }

        if (reason.StartsWith("Coordinates", StringComparison.OrdinalIgnoreCase)
            || reason.StartsWith("Elevation", StringComparison.OrdinalIgnoreCase))
        {
            return "Coordinates exceed Revit 10-mile extent limit";
        }

        if (reason.StartsWith("Non-finite", StringComparison.OrdinalIgnoreCase))
        {
            return "Non-finite coordinates";
        }

        return NormalizeNumbers(reason).TrimEnd('.');
    }

    private static string NormalizeNumbers(string value)
        => NumberTokenRegex().Replace(value, "#");

    private sealed record WarningItem(string Message, string GroupKey);

    [GeneratedRegex(@"^\[(?<pass>[^\]]+)\]\s+Skipped\s+(?<id>[^:]+):\s*(?<reason>.+)$", RegexOptions.Compiled)]
    private static partial Regex SkipMessageRegex();

    [GeneratedRegex(@"-?\d+(\.\d+)?", RegexOptions.Compiled)]
    private static partial Regex NumberTokenRegex();
}
