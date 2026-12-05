using System.Text.Json;
using System.Text.Json.Serialization;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

/// <summary>Retain one session for the lifetime of a conversion intent, including retries.</summary>
public sealed partial class ConversionQuestionSession
{
    private const int Version = 1;
    private const int QuestionLimit = 5;
    private string? jobId;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        PropertyNameCaseInsensitive = false
    };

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
        if (json.Length > 32768)
            throw new JsonException("Question payload is too large.");

        var batch = incremental
            ? new ConversionQuestionBatch(Version, [JsonSerializer.Deserialize<ConversionQuestion>(json, JsonOptions)!])
            : JsonSerializer.Deserialize<ConversionQuestionBatch>(json, JsonOptions);
        if (batch is not { Version: Version, Questions: not null } || batch.Questions.Count > QuestionLimit)
            throw new JsonException("Invalid conversion question batch.");

        foreach (var question in batch.Questions)
            Validate(question, evidenceIds);

        lock (sync)
        {
            var staged = new Dictionary<string, ConversionQuestion>(questions, StringComparer.Ordinal);
            var added = new List<ConversionQuestion>();
            var revalidated = new HashSet<string>(StringComparer.Ordinal);
            var overflow = false;
            var lastOrder = 0;

            foreach (var question in batch.Questions)
            {
                if (question.Order <= lastOrder)
                    throw new JsonException("Conversion questions must arrive in order.");

                lastOrder = question.Order;
                if (staged.TryGetValue(question.Id, out var previous))
                {
                    if (requiresRevalidation.Contains(question.Id) && previous.Order == question.Order &&
                        previous.DependencyIds.SequenceEqual(question.DependencyIds) && question.DependencyIds.All(answers.ContainsKey))
                    {
                        staged[question.Id] = question;
                        revalidated.Add(question.Id);
                        added.Add(question);
                    }

                    continue;
                }

                if (staged.Values.Any(existing => existing.Order >= question.Order) ||
                    !question.DependencyIds.All(id => staged.TryGetValue(id, out var dependency) && dependency.Order < question.Order))
                    throw new JsonException("Invalid question order or dependencies.");

                if (staged.Count >= QuestionLimit)
                {
                    overflow = true;
                    continue;
                }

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

    private static void Validate(ConversionQuestion? question, IReadOnlySet<string>? evidenceIds)
    {
        if (question is not { Version: Version, Order: > 0, Options.Count: >= 2 and <= 4 } ||
            !ValidId(question.Id) || !ValidText(question.Prompt, 600) ||
            !ValidText(question.Rationale, 600) ||
            question.Uncertainty is not null && !ValidText(question.Uncertainty, 600) ||
            question.DependencyIds is null || question.EvidenceIds is null ||
            question.DependencyIds.Count >= QuestionLimit || question.EvidenceIds.Count > 12 ||
            question.DependencyIds.Any(id => !ValidId(id) || id == question.Id) ||
            question.EvidenceIds.Any(id => !ValidText(id, 160) || evidenceIds is not null && !evidenceIds.Contains(id)) ||
            question.EvidenceIds.Count == 0 && question.Uncertainty is null ||
            question.Options.Any(option => option is null || !ValidId(option.Id) || !ValidText(option.Label, 240)) ||
            question.Options.Select(option => option.Id).Distinct(StringComparer.Ordinal).Count() != question.Options.Count ||
            !question.Options.Any(option => option.Id == question.RecommendedOptionId))
        {
            throw new JsonException("Invalid conversion question.");
        }
    }

    private static bool ValidText(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maxLength && !value.Any(char.IsControl);

    private static bool ValidId(string? value) =>
        ValidText(value, 80) && value!.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or ':' or '.');
}
