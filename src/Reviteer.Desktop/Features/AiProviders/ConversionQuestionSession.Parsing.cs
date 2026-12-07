using System.Text.Json;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed partial class ConversionQuestionSession
{
    private const int QuestionPayloadLimit = 65536;
    private readonly List<string> parseDiagnostics = [];

    /// <summary>Returns and clears notes about question content dropped during <see cref="Accept"/> (for the response trace).</summary>
    public IReadOnlyList<string> DrainDiagnostics()
    {
        lock (sync)
        {
            var notes = parseDiagnostics.ToArray();
            parseDiagnostics.Clear();
            return notes;
        }
    }

    public IReadOnlyList<ConversionQuestion> Accept(
        string json,
        bool incremental,
        IReadOnlySet<string>? evidenceIds = null,
        string locale = "en")
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > QuestionPayloadLimit)
            throw new JsonException("Question payload is empty or too large.");
        if (locale is not ("en" or "ar"))
            throw new JsonException("Question locale is unsupported.");

        var normalized = ExtractBatchJson(json);
        var dropped = new List<string>();
        var parsedQuestions = ParseQuestions(normalized, incremental, locale, dropped);
        var allowedEvidence = evidenceIds ?? new HashSet<string>(StringComparer.Ordinal);

        for (var index = 0; index < parsedQuestions.Count; index++)
        {
            var question = parsedQuestions[index];
            var known = question.EvidenceIds.Where(allowedEvidence.Contains).ToArray();
            if (known.Length == question.EvidenceIds.Count)
                continue;
            dropped.Add($"question '{question.Id}': dropped {question.EvidenceIds.Count - known.Length} unknown evidence id(s)");
            parsedQuestions[index] = question with { EvidenceIds = known };
        }

        lock (sync)
        {
            var stagedQuestions = new Dictionary<string, ConversionQuestion>(questions, StringComparer.Ordinal);
            var stagedDecisionIds = new Dictionary<string, string>(questionByDecisionId, StringComparer.Ordinal);
            var stagedStatuses = new Dictionary<string, GuidedDecisionStatus>(statuses, StringComparer.Ordinal);
            var stagedSelectedOptions = new Dictionary<string, string>(selectedOptions, StringComparer.Ordinal);
            var stagedRevalidation = new HashSet<string>(requiresRevalidation, StringComparer.Ordinal);
            var added = new List<ConversionQuestion>();
            var revalidated = new HashSet<string>(StringComparer.Ordinal);
            var questionIds = new HashSet<string>(StringComparer.Ordinal);
            var decisionIds = new HashSet<string>(StringComparer.Ordinal);
            var incomingByDecisionId = parsedQuestions
                .GroupBy(question => question.DecisionId!, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            var overflow = false;
            var lastOrder = stagedQuestions.Count == 0 ? 0 : stagedQuestions.Values.Max(question => question.Order);

            foreach (var rawQuestion in parsedQuestions.OrderBy(question => question.Order))
            {
                if (!questionIds.Add(rawQuestion.Id))
                    throw new JsonException("Question batch contains a duplicate question ID.");
                if (!decisionIds.Add(rawQuestion.DecisionId!))
                    continue;

                var previousQuestionId = stagedDecisionIds.GetValueOrDefault(rawQuestion.DecisionId!);
                var isRevalidation = previousQuestionId == rawQuestion.Id && stagedRevalidation.Contains(rawQuestion.Id);
                if (previousQuestionId is not null && !isRevalidation)
                    continue;

                var assignedOrder = isRevalidation
                    ? stagedQuestions[rawQuestion.Id].Order
                    : rawQuestion.Order > lastOrder ? rawQuestion.Order : lastOrder + 1;
                try
                {
                    ValidateDependencies(rawQuestion, assignedOrder, stagedQuestions, stagedDecisionIds, incomingByDecisionId);
                }
                catch (JsonException ex) when (!incremental)
                {
                    dropped.Add($"question '{rawQuestion.Id}': {ex.Message}");
                    continue;
                }

                if (isRevalidation)
                {
                    var previous = stagedQuestions[rawQuestion.Id];
                    if (!previous.DependencyIds.SequenceEqual(rawQuestion.DependencyIds, StringComparer.Ordinal))
                        throw new JsonException("Revalidated question changed its prerequisite decisions.");

                    var updated = rawQuestion with { Order = assignedOrder, CardRevision = previous.CardRevision + 1 };
                    stagedQuestions[updated.Id] = updated;
                    stagedStatuses[updated.Id] = GuidedDecisionStatus.Open;
                    stagedSelectedOptions.Remove(updated.Id);
                    stagedRevalidation.Remove(updated.Id);
                    revalidated.Add(updated.Id);
                    added.Add(updated);
                    continue;
                }

                if (stagedDecisionIds.Count >= QuestionLimit)
                {
                    overflow = true;
                    dropped.Add($"question '{rawQuestion.Id}': dropped, over the {QuestionLimit}-question limit");
                    continue;
                }

                var accepted = rawQuestion with { Order = assignedOrder, CardRevision = 1 };
                lastOrder = assignedOrder;
                stagedQuestions.Add(accepted.Id, accepted);
                stagedDecisionIds.Add(accepted.DecisionId!, accepted.Id);
                stagedStatuses.Add(accepted.Id, GuidedDecisionStatus.Open);
                added.Add(accepted);
            }

            questions.Clear();
            foreach (var (id, question) in stagedQuestions)
                questions.Add(id, question);
            questionByDecisionId.Clear();
            foreach (var (id, questionId) in stagedDecisionIds)
                questionByDecisionId.Add(id, questionId);
            statuses.Clear();
            foreach (var (id, status) in stagedStatuses)
                statuses.Add(id, status);
            selectedOptions.Clear();
            foreach (var (id, optionId) in stagedSelectedOptions)
                selectedOptions.Add(id, optionId);
            requiresRevalidation.Clear();
            requiresRevalidation.UnionWith(stagedRevalidation);
            questionLimitExceeded |= overflow;
            parseDiagnostics.AddRange(dropped);
            if (parseDiagnostics.Count > 64)
                parseDiagnostics.RemoveRange(0, parseDiagnostics.Count - 64);

            return added.Where(question =>
                    statuses[question.Id] == GuidedDecisionStatus.Open &&
                    !requiresRevalidation.Contains(question.Id) &&
                    DependenciesResolved(question))
                .OrderBy(question => question.Order)
                .ToArray();
        }
    }

    private static void ValidateDependencies(
        ConversionQuestion question,
        int assignedOrder,
        Dictionary<string, ConversionQuestion> existingQuestions,
        Dictionary<string, string> existingDecisionIds,
        Dictionary<string, ConversionQuestion> incomingQuestions)
    {
        foreach (var dependencyId in question.DependencyIds)
        {
            if (dependencyId == question.DecisionId)
                throw new JsonException("A question cannot depend on itself.");

            if (existingDecisionIds.TryGetValue(dependencyId, out var existingQuestionId))
            {
                if (existingQuestions[existingQuestionId].Order >= assignedOrder)
                    throw new JsonException("Question dependency must precede the dependent question.");
                continue;
            }

            if (!incomingQuestions.TryGetValue(dependencyId, out var incomingDependency))
                throw new JsonException("Question batch contains a dangling dependency.");
            if (incomingDependency.Order >= assignedOrder)
                throw new JsonException("Question dependency must precede the dependent question.");
        }
    }

    private static List<ConversionQuestion> ParseQuestions(string json, bool incremental, string locale, List<string> dropped)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (incremental)
            return [ParseQuestion(root, locale)];

        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("version", out var version) ||
            version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var batchVersion) ||
            batchVersion != ProtocolVersion)
        {
            throw new JsonException("Unsupported or missing conversion question batch version.");
        }

        if (root.TryGetProperty("buildJobScopeId", out _))
            throw new JsonException("Provider responses cannot claim a local build job.");
        if (!root.TryGetProperty("questions", out var questionsElement) || questionsElement.ValueKind != JsonValueKind.Array)
            throw new JsonException("Missing questions array.");
        if (questionsElement.GetArrayLength() > 32)
            throw new JsonException("Question batch exceeds the accepted item bound.");

        var questions = new List<ConversionQuestion>(questionsElement.GetArrayLength());
        var index = 0;
        string? firstError = null;
        foreach (var item in questionsElement.EnumerateArray())
        {
            index++;
            try
            {
                questions.Add(ParseQuestion(item, locale));
            }
            catch (JsonException ex)
            {
                firstError ??= ex.Message;
                dropped.Add($"question #{index}: invalid, skipped ({ex.Message})");
            }
        }

        if (questions.Count == 0 && firstError is not null)
            throw new JsonException($"No valid questions in batch: {firstError}");
        return questions;
    }

    /// <summary>Arabic costs more tokens per character, so prompt and rationale use a lower character cap.</summary>
    public const int ArabicTextLimit = 400;

    private static ConversionQuestion ParseQuestion(JsonElement element, string locale)
    {
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty("version", out var version) ||
            version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var questionVersion) ||
            questionVersion != ProtocolVersion)
        {
            throw new JsonException("Unsupported or missing question version.");
        }

        var order = ReadPositiveInteger(element, "order");
        var id = ReadSlug(element, "id");
        var decisionId = ReadOptionalString(element, "decisionId") is { Length: > 0 } suppliedDecisionId
            ? ReadSlugValue(suppliedDecisionId, "decisionId")
            : id;
        var textLimit = locale == "ar" ? ArabicTextLimit : 600;
        var prompt = NormalizeText(ReadRequiredString(element, "prompt"), textLimit);
        if (prompt.Length == 0)
            throw new JsonException("Question prompt is empty.");

        var optionsElement = ReadArray(element, "options");
        if (optionsElement.GetArrayLength() is < 2 or > 4)
            throw new JsonException("Question must provide between 2 and 4 options.");
        var options = new List<ConversionQuestionOption>(optionsElement.GetArrayLength());
        var droppedOptionIds = new HashSet<string>(StringComparer.Ordinal);
        var optionIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var optionElement in optionsElement.EnumerateArray())
        {
            if (optionElement.ValueKind != JsonValueKind.Object)
                throw new JsonException("Question option must be an object.");
            var optionId = ReadSlug(optionElement, "id");
            if (!optionIds.Add(optionId))
                throw new JsonException("Question contains duplicate option IDs.");
            var label = NormalizeText(ReadRequiredString(optionElement, "label"), locale == "ar" ? 160 : 240);
            if (label.Length == 0)
                throw new JsonException("Question option label is empty.");

            var action = ParseAction(optionElement, optionId);
            var effect = ParseEffect(optionElement);
            // Lenient by design: a slightly inconsistent option is normalized, never a reason to discard the whole AI
            // reply (each discarded reply is a paid retry). A non-resolve option cannot change the mapping.
            if (effect != GuidedQuestionOptionEffect.Unverified && action != GuidedQuestionAction.Resolve)
                effect = GuidedQuestionOptionEffect.Unverified;
            var (targetCategory, targetFamily, targetDisposition) = ParseTarget(optionElement, effect, action);
            // An option that names what it builds is a mapping change, whatever effect the model wrote.
            if ((targetCategory ?? targetDisposition) is not null && effect is GuidedQuestionOptionEffect.Unverified
                or GuidedQuestionOptionEffect.KeepExistingMapping)
                effect = GuidedQuestionOptionEffect.ChangeMapping;
            var verificationTask = ReadOptionalString(optionElement, "verificationTask");
            if (action == GuidedQuestionAction.Verify && string.IsNullOrWhiteSpace(verificationTask))
                verificationTask = $"Provide verified information for: {prompt}";
            if (verificationTask is { Length: > 240 })
                verificationTask = verificationTask[..240];
            // Simplified never offers "decide later" or a way out of the chat: only concrete choices (GUIDE-03).
            if (action == GuidedQuestionAction.Defer || PointsToAdvanced(optionId, label))
            {
                droppedOptionIds.Add(optionId);
                continue;
            }
            label = CanonicalActionLabel(action, label, locale);
            options.Add(new ConversionQuestionOption(optionId, label, action, verificationTask, effect,
                targetCategory, targetFamily, targetDisposition));
        }

        if (options.Count < 2)
            throw new JsonException("Question must provide between 2 and 4 options.");
        options = DisambiguateEffectLabels(options, locale);

        var recommendedOptionId = ReadSlug(element, "recommendedOptionId");
        if (droppedOptionIds.Contains(recommendedOptionId))
            recommendedOptionId = options[0].Id;
        if (!optionIds.Contains(recommendedOptionId))
            throw new JsonException("Recommended option must match one supplied option.");

        var dependencies = ReadStringArray(element, "dependencyIds", maxCount: 4)
            .Select(value => SanitizeSlug(value, ""))
            .ToArray();
        if (dependencies.Distinct(StringComparer.Ordinal).Count() != dependencies.Length)
            throw new JsonException("Question contains duplicate dependency IDs.");

        var evidence = ReadStringArray(element, "evidenceIds", maxCount: 12)
            .Select(value => NormalizeText(value, 160))
            .ToArray();
        if (evidence.Distinct(StringComparer.Ordinal).Count() != evidence.Length)
            throw new JsonException("Question contains duplicate evidence IDs.");

        var rationale = NormalizeText(ReadRequiredString(element, "rationale"), textLimit);
        if (rationale.Length == 0)
            throw new JsonException("Question rationale is empty.");
        var uncertainty = ReadOptionalString(element, "uncertainty");
        if (uncertainty is { Length: > 600 })
            uncertainty = uncertainty[..600];

        return new ConversionQuestion(
            ProtocolVersion,
            id,
            order,
            dependencies,
            prompt,
            options,
            recommendedOptionId,
            rationale,
            evidence,
            string.IsNullOrWhiteSpace(uncertainty) ? null : NormalizeText(uncertainty, 600),
            decisionId,
            1);
    }

    private static GuidedQuestionAction ParseAction(JsonElement option, string optionId)
    {
        var reservedAction = ReservedActionFor(optionId);
        if (!option.TryGetProperty("action", out var actionElement))
        {
            return reservedAction ?? GuidedQuestionAction.Resolve;
        }

        if (actionElement.ValueKind != JsonValueKind.String ||
            !Enum.TryParse<GuidedQuestionAction>(actionElement.GetString(), ignoreCase: true, out var action) ||
            !Enum.IsDefined(action))
        {
            throw new JsonException("Question option action is unsupported.");
        }
        if (reservedAction is { } requiredAction && action != requiredAction)
            throw new JsonException("Question option ID conflicts with its reserved guided action.");
        return action;
    }

    private static GuidedQuestionAction? ReservedActionFor(string optionId)
    {
        var normalized = optionId.StartsWith("opt-", StringComparison.OrdinalIgnoreCase)
            ? optionId[4..]
            : optionId;
        return normalized.ToLowerInvariant() switch
        {
            "verify" => GuidedQuestionAction.Verify,
            "wait" => GuidedQuestionAction.Wait,
            "partial" or "partial-export" or "allow-partial-export" => GuidedQuestionAction.ProposePartialExport,
            "defer" or "handoff" => GuidedQuestionAction.Defer,
            _ => null
        };
    }

    /// <summary>Simplified never offers an option that leaves the chat for Advanced mode (GUIDE-03).</summary>
    private static bool PointsToAdvanced(string optionId, string label) =>
        AdvancedPattern.IsMatch(optionId) || AdvancedPattern.IsMatch(label);

    private static readonly System.Text.RegularExpressions.Regex AdvancedPattern = new(
        "advanced|hand-?off|expert (mode|screen)|المتقدم|متقدم",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(100));

    private static string CanonicalActionLabel(GuidedQuestionAction action, string label, string locale) => action switch
    {
        GuidedQuestionAction.Verify => locale == "ar" ? "تحقق من المعلومات" : "Verify the information",
        GuidedQuestionAction.Wait => locale == "ar" ? "انتظر — حل كل الطبقات قبل البناء" : "Wait — resolve all layers before building",
        GuidedQuestionAction.ProposePartialExport => locale == "ar" ? "اقتراح تصدير جزئي للمراجعة" : "Propose partial export for review",
        _ => label
    };

    private static GuidedQuestionOptionEffect ParseEffect(JsonElement option)
    {
        if (!option.TryGetProperty("effect", out var effectElement))
            return GuidedQuestionOptionEffect.Unverified;
        if (effectElement.ValueKind != JsonValueKind.String ||
            !Enum.TryParse<GuidedQuestionOptionEffect>(effectElement.GetString(), ignoreCase: true, out var effect) ||
            !Enum.IsDefined(effect))
        {
            throw new JsonException("Question option effect is unsupported.");
        }
        return effect;
    }

    private static readonly HashSet<string> TargetCategories = new(
        Reviteer.Enrichment.Features.DeterministicMapping.LayerSuggestions.SupportedRevitCategories
            .Append("Ignore").Append("HeightAnnotations").Append("TextNotes"),
        StringComparer.OrdinalIgnoreCase);

    /// <summary>Reads an option's build target, dropping any part that is invalid or does not fit the option.</summary>
    private static (string? Category, string? Family, string? Disposition) ParseTarget(
        JsonElement option, GuidedQuestionOptionEffect effect, GuidedQuestionAction action)
    {
        var category = ReadOptionalString(option, "targetCategory")?.Trim();
        var family = ReadOptionalString(option, "targetFamily")?.Trim();
        var disposition = ReadOptionalString(option, "targetDisposition")?.Trim();
        if (string.IsNullOrEmpty(category)) category = null;
        if (string.IsNullOrEmpty(family)) family = null;
        if (string.IsNullOrEmpty(disposition)) disposition = null;
        if (category is null && family is null && disposition is null ||
            effect == GuidedQuestionOptionEffect.Exclude || action != GuidedQuestionAction.Resolve)
            return (null, null, null);
        if (category is not null && !TargetCategories.TryGetValue(category, out category))
            category = null;
        if (family is not null && (family.Length > 128 || family.Any(char.IsControl) || category is null))
            family = null;
        disposition = disposition is not null && Enum.TryParse<CadTextDisposition>(disposition, ignoreCase: true, out var parsed) &&
            Enum.IsDefined(parsed)
                ? parsed.ToString()
                : null;
        return (category, family, disposition);
    }

    /// <summary>Keeps the model's own labels; a mapping option with an empty or duplicated label falls back to generic text naming its target.</summary>
    private static List<ConversionQuestionOption> DisambiguateEffectLabels(List<ConversionQuestionOption> options, string locale)
    {
        var duplicated = options.GroupBy(option => option.Label, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return options.Select(option =>
            option.Effect != GuidedQuestionOptionEffect.Unverified &&
            (string.IsNullOrWhiteSpace(option.Label) || duplicated.Contains(option.Label))
                ? option with { Label = CanonicalEffectLabel(option, locale) }
                : option).ToList();
    }

    internal static string TargetName(ConversionQuestionOption option) =>
        option.TargetFamily is { } family && option.TargetCategory is { } category ? $"{category} / {family}"
        : option.TargetCategory ?? option.TargetDisposition ?? option.TargetFamily ?? string.Empty;

    private static string CanonicalEffectLabel(ConversionQuestionOption option, string locale)
    {
        var target = TargetName(option);
        var arabic = locale == "ar";
        return option.Effect switch
        {
            GuidedQuestionOptionEffect.KeepExistingMapping => arabic ? "الإبقاء على تعيين ملف التعريف الحالي" : "Keep the current profile mapping",
            GuidedQuestionOptionEffect.ChangeMapping when target.Length > 0 => arabic ? $"تغيير التعيين إلى {target}" : $"Change this mapping to {target}",
            GuidedQuestionOptionEffect.ChangeMapping => arabic ? "تغيير هذا التعيين" : "Change this mapping",
            GuidedQuestionOptionEffect.Exclude => arabic ? "استبعاد العنصر من البناء" : "Exclude this item from the build",
            _ => throw new ArgumentOutOfRangeException(nameof(option))
        };
    }

    private static int ReadPositiveInteger(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt32(out var number) || number <= 0)
            throw new JsonException($"Question {name} must be a positive integer.");
        return number;
    }

    private static string ReadSlug(JsonElement element, string name)
    {
        var raw = ReadRequiredString(element, name).Trim();
        return ReadSlugValue(raw, name);
    }

    private static string ReadSlugValue(string raw, string name)
    {
        raw = raw.Trim();
        if (raw.Length is 0 or > 80 || !char.IsAsciiLetterOrDigit(raw[0]) ||
            raw.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_' or ':' or '.')))
            throw new JsonException($"Question {name} must be a stable ASCII identifier.");
        return raw;
    }

    private static JsonElement ReadArray(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
            throw new JsonException($"Question {name} must be an array.");
        return value;
    }

    private static string[] ReadStringArray(JsonElement element, string name, int maxCount)
    {
        if (!element.TryGetProperty(name, out var present) || present.ValueKind == JsonValueKind.Null)
            return [];
        var values = ReadArray(element, name);
        if (values.GetArrayLength() > maxCount)
            throw new JsonException($"Question {name} exceeds its item bound.");
        var result = new List<string>(values.GetArrayLength());
        foreach (var item in values.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
                throw new JsonException($"Question {name} must contain non-empty strings.");
            result.Add(item.GetString()!);
        }
        return result.ToArray();
    }

    private static string ReadRequiredString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text
            : throw new JsonException($"Question {name} is required.");

    private static string? ReadOptionalString(JsonElement element, string name) =>
        !element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null
            ? null
            : value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : throw new JsonException($"Question {name} must be a string or null.");

    private static string NormalizeText(string value, int maxLength)
    {
        var filtered = new string(value.Trim().Where(character => !char.IsControl(character) || character is '\r' or '\n' or '\t').ToArray());
        if (string.IsNullOrWhiteSpace(filtered)) return string.Empty;
        return filtered.Length <= maxLength ? filtered : filtered[..maxLength];
    }

    private static string SanitizeSlug(string? raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        var chars = raw.Trim().Select(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or ':' or '.' ? character : '-').ToArray();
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

        if (TryExtractFirstJsonObject(trimmed, out var json, out _))
            return json;

        var firstBrace = trimmed.IndexOf('{');
        var lastBrace = trimmed.LastIndexOf('}');
        return firstBrace >= 0 && lastBrace > firstBrace
            ? trimmed[firstBrace..(lastBrace + 1)]
            : trimmed;
    }

    /// <summary>
    /// Reads the first complete JSON object that starts at the first '{' and ignores any text before or after it.
    /// Returns false while the object is still incomplete (used to buffer streamed pretty-printed JSON).
    /// </summary>
    internal static bool TryExtractFirstJsonObject(string text, out string json, out int consumedChars)
    {
        json = "";
        consumedChars = 0;
        var start = text.IndexOf('{');
        if (start < 0) return false;

        var bytes = System.Text.Encoding.UTF8.GetBytes(text[start..]);
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip });
        try
        {
            if (!reader.Read() || !reader.TrySkip())
                return false;
        }
        catch (JsonException)
        {
            return false;
        }

        var end = checked((int)reader.BytesConsumed);
        json = System.Text.Encoding.UTF8.GetString(bytes, 0, end);
        consumedChars = start + json.Length;
        return true;
    }
}
