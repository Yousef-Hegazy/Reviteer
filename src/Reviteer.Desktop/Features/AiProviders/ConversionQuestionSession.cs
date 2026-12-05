using System.Text.Json;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

/// <summary>Retain one session for the lifetime of a conversion intent, including retries.</summary>
public sealed partial class ConversionQuestionSession
{
    private const int Version = 1;
    private const int QuestionLimit = 5;
    private string? jobId;

    private readonly object sync = new();
    private readonly Dictionary<string, ConversionQuestion> questions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> answers = new(StringComparer.Ordinal);
    private readonly HashSet<string> requiresRevalidation = new(StringComparer.Ordinal);
    private bool requiresAdvancedReview;

    public bool RequiresAdvancedReview
    {
        get { lock (sync) return requiresAdvancedReview; }
    }

    public IReadOnlyDictionary<string, string> GetAnswers()
    {
        lock (sync) return new Dictionary<string, string>(answers, StringComparer.Ordinal);
    }

    public IReadOnlyList<ConversionQuestion> GetHistory()
    {
        lock (sync) return questions.Values.OrderBy(question => question.Order).ToArray();
    }

    internal IReadOnlyList<ConversionQuestion> GetAvailableQuestions()
    {
        lock (sync)
            return questions.Values.Where(question => !requiresRevalidation.Contains(question.Id) &&
                question.DependencyIds.All(answers.ContainsKey)).OrderBy(question => question.Order).ToArray();
    }

    internal bool HasQueuedQuestions
    {
        get { lock (sync) return questions.Keys.Any(id => !answers.ContainsKey(id)); }
    }

    internal bool TryBind(string intentId)
    {
        lock (sync)
        {
            jobId ??= intentId;
            return jobId == intentId;
        }
    }

    internal bool QuestionLimitReached
    {
        get { lock (sync) return questions.Count >= QuestionLimit && requiresRevalidation.Count == 0; }
    }

    public bool Answer(string questionId, string optionId)
    {
        lock (sync)
        {
            if (!questions.TryGetValue(questionId, out var question) ||
                requiresRevalidation.Contains(questionId) ||
                !question.Options.Any(option => option.Id == optionId) ||
                !question.DependencyIds.All(answers.ContainsKey))
            {
                return false;
            }

            var added = answers.TryAdd(questionId, optionId);
            if (added)
            {
                foreach (var dependent in questions.Values.Where(item => item.DependencyIds.Contains(questionId)))
                    requiresRevalidation.Add(dependent.Id);
            }
            var accepted = added || answers[questionId] == optionId;
            requiresAdvancedReview |= accepted && optionId == "defer";
            return accepted;
        }
    }

    public IReadOnlyList<ConversionQuestion> Accept(string json, bool incremental, IReadOnlySet<string>? evidenceIds = null)
    {
        _ = evidenceIds;
        if (json.Length > 65536)
            throw new JsonException("Question payload is too large.");

        var normalized = ExtractBatchJson(json);
        var parsedQuestions = ParseQuestions(normalized, incremental);

        lock (sync)
        {
            var staged = new Dictionary<string, ConversionQuestion>(questions, StringComparer.Ordinal);
            var added = new List<ConversionQuestion>();
            var revalidated = new HashSet<string>(StringComparer.Ordinal);
            var overflow = parsedQuestions.Count > QuestionLimit;
            var lastOrder = staged.Count > 0 ? staged.Values.Max(q => q.Order) : 0;

            foreach (var rawQuestion in parsedQuestions.OrderBy(q => q.Order))
            {
                if (staged.TryGetValue(rawQuestion.Id, out var previous))
                {
                    if (requiresRevalidation.Contains(rawQuestion.Id) && previous.Order == rawQuestion.Order &&
                        previous.DependencyIds.SequenceEqual(rawQuestion.DependencyIds) && rawQuestion.DependencyIds.All(answers.ContainsKey))
                    {
                        staged[rawQuestion.Id] = rawQuestion;
                        revalidated.Add(rawQuestion.Id);
                        added.Add(rawQuestion);
                    }

                    continue;
                }

                if (staged.Count >= QuestionLimit)
                {
                    overflow = true;
                    continue;
                }

                var assignedOrder = rawQuestion.Order > lastOrder ? rawQuestion.Order : lastOrder + 1;
                lastOrder = assignedOrder;
                var validDeps = rawQuestion.DependencyIds
                    .Where(id => id != rawQuestion.Id && staged.TryGetValue(id, out var dep) && dep.Order < assignedOrder)
                    .Take(QuestionLimit - 1)
                    .ToArray();
                var question = rawQuestion with { Order = assignedOrder, DependencyIds = validDeps };

                staged.Add(question.Id, question);
                added.Add(question);
            }

            foreach (var question in added)
                questions[question.Id] = question;
            requiresRevalidation.ExceptWith(revalidated);

            requiresAdvancedReview |= overflow;
            return added.Where(question => question.DependencyIds.All(answers.ContainsKey)).ToArray();
        }
    }

    private static List<ConversionQuestion> ParseQuestions(string json, bool incremental)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (incremental)
            return [ParseQuestion(root, 1)];

        JsonElement questionsEl;
        if (root.ValueKind == JsonValueKind.Array)
        {
            questionsEl = root;
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("version", out var verEl) && verEl.ValueKind == JsonValueKind.Number && verEl.TryGetInt32(out var ver) && ver != Version)
                throw new JsonException("Unsupported conversion question batch version.");

            if (root.TryGetProperty("questions", out var qProp) && qProp.ValueKind == JsonValueKind.Array)
            {
                questionsEl = qProp;
            }
            else if (root.TryGetProperty("buildJobScopeId", out var jobEl) && jobEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(jobEl.GetString()))
            {
                return [];
            }
            else
            {
                throw new JsonException("Missing questions array.");
            }
        }
        else
        {
            throw new JsonException("Expected JSON object or array.");
        }

        var list = new List<ConversionQuestion>();
        var idx = 0;
        foreach (var item in questionsEl.EnumerateArray())
        {
            idx++;
            list.Add(ParseQuestion(item, idx));
        }
        return list;
    }

    private static ConversionQuestion ParseQuestion(JsonElement el, int fallbackOrder)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new JsonException("Question entry must be a JSON object.");

        if (el.TryGetProperty("version", out var verEl) && verEl.ValueKind == JsonValueKind.Number && verEl.TryGetInt32(out var ver) && ver != Version)
            throw new JsonException("Unsupported question version.");

        var order = el.TryGetProperty("order", out var ordEl) && ordEl.ValueKind == JsonValueKind.Number && ordEl.TryGetInt32(out var parsedOrd) && parsedOrd > 0
            ? parsedOrd
            : fallbackOrder;

        var prompt = ReadString(el, "prompt") is { Length: > 0 } p
            ? NormalizeText(p, 600)
            : throw new JsonException("Question is missing prompt.");

        if (!el.TryGetProperty("options", out var optsEl) || optsEl.ValueKind != JsonValueKind.Array)
            throw new JsonException("Question is missing options.");

        var options = new List<ConversionQuestionOption>();
        var seenOptIds = new HashSet<string>(StringComparer.Ordinal);
        var optIdx = 0;
        foreach (var opt in optsEl.EnumerateArray())
        {
            if (options.Count >= 4) break;
            if (opt.ValueKind != JsonValueKind.Object) continue;
            var labelRaw = ReadString(opt, "label");
            if (string.IsNullOrWhiteSpace(labelRaw)) continue;
            optIdx++;
            var baseId = SanitizeSlug(ReadString(opt, "id"), $"option-{optIdx}");
            var optId = baseId;
            if (!seenOptIds.Add(optId))
            {
                optId = SanitizeSlug($"{baseId}-{optIdx}", $"option-{optIdx}");
                seenOptIds.Add(optId);
            }
            options.Add(new ConversionQuestionOption(optId, NormalizeText(labelRaw, 240)));
        }

        if (options.Count < 2)
            throw new JsonException("Question must provide at least 2 valid options.");

        var id = SanitizeSlug(ReadString(el, "id"), $"decision-{order}");
        var rationaleRaw = ReadString(el, "rationale");
        var rationale = string.IsNullOrWhiteSpace(rationaleRaw) ? prompt : NormalizeText(rationaleRaw, 600);
        var uncertaintyRaw = ReadString(el, "uncertainty");
        var uncertainty = string.IsNullOrWhiteSpace(uncertaintyRaw) ? null : NormalizeText(uncertaintyRaw, 600);

        var recRaw = ReadString(el, "recommendedOptionId");
        var recommendedOptionId = options.FirstOrDefault(o => string.Equals(o.Id, recRaw, StringComparison.Ordinal))?.Id
            ?? options[0].Id;

        var deps = ReadStringArray(el, "dependencyIds")
            .Select(d => SanitizeSlug(d, ""))
            .Where(d => d.Length > 0 && d != id)
            .Distinct(StringComparer.Ordinal)
            .Take(QuestionLimit - 1)
            .ToArray();

        var evs = ReadStringArray(el, "evidenceIds")
            .Select(e => NormalizeText(e, 160))
            .Where(e => e.Length > 0)
            .Take(12)
            .ToArray();

        return new ConversionQuestion(
            Version,
            id,
            order,
            deps,
            prompt,
            options,
            recommendedOptionId,
            rationale,
            evs,
            uncertainty);
    }

    private static string? ReadString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;

    private static IEnumerable<string> ReadStringArray(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Array)
            yield break;
        foreach (var item in prop.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } s)
                yield return s;
        }
    }

    private static string NormalizeText(string value, int maxLength)
    {
        var filtered = new string(value.Trim().Where(c => !char.IsControl(c) || c is '\r' or '\n' or '\t').ToArray());
        if (string.IsNullOrWhiteSpace(filtered)) return string.Empty;
        return filtered.Length <= maxLength ? filtered : filtered[..maxLength];
    }

    private static string SanitizeSlug(string? raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        var chars = raw.Trim().Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or ':' or '.' ? c : '-').ToArray();
        var slug = new string(chars).Trim('-');
        if (slug.Length == 0) return fallback;
        return slug.Length <= 80 ? slug : slug[..80];
    }

    private static string ExtractBatchJson(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewline = trimmed.IndexOf('\n');
            var lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
            if (firstNewline >= 0 && lastFence > firstNewline)
                trimmed = trimmed[(firstNewline + 1)..lastFence].Trim();
        }

        if (trimmed.StartsWith('{') && trimmed.EndsWith('}'))
            return trimmed;

        var firstBrace = trimmed.IndexOf('{');
        var lastBrace = trimmed.LastIndexOf('}');
        return firstBrace >= 0 && lastBrace > firstBrace
            ? trimmed[firstBrace..(lastBrace + 1)]
            : trimmed;
    }
}
