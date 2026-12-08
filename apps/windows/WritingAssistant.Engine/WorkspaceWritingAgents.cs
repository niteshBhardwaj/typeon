using System.Text.RegularExpressions;

namespace WritingAssistant.Engine;

public enum WritingAgent { Humanizer, Paraphraser, ReaderReactions, Resume }
public enum ReaderAudience { Teammate, Manager, Customer }
public enum ResumeSection { Experience, Education, Certification }

public readonly record struct AgentPassage(int Start, int Length)
{
    public int End => Start + Length;
}

public sealed record AgentReview(long Revision, AgentPassage Range, string Original, string? Replacement, string Feedback)
{
    public bool CanApply(string draft, AgentPassage activeRange, long revision) =>
        Replacement is not null && Replacement != Original && revision == Revision && activeRange == Range &&
        Range.Start >= 0 && Range.Length > 0 && Range.Start <= draft.Length - Range.Length &&
        draft.AsSpan(Range.Start, Range.Length).SequenceEqual(Original);
}

public static class WorkspaceWritingAgents
{
    public const int PassageLimit = 4096;

    // Quoted material, addresses and links are copied verbatim during local rewrites.
    private static readonly Regex ProtectedText = new(
        """https?://\S+|www\.\S+|\S+@\S+|"[^"]*(?:"|$)|“[^”]*(?:”|$)|‘[^’]*(?:’|$)|(?<![\p{L}\p{N}])'[^']*(?:'|$)""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex LineEnd = new(@"\r\n|[\r\n\u2028\u2029]", RegexOptions.CultureInvariant);
    private static readonly Regex SectionEnd = new(@"(?>\r\n|[\r\n\u2028\u2029])[^\S\r\n\u2028\u2029]*(?>\r\n|[\r\n\u2028\u2029])",
        RegexOptions.CultureInvariant);
    private static readonly Regex Acronym = new(@"\b[A-Z]{2,}\b", RegexOptions.CultureInvariant);
    private static readonly Regex VagueReference = new(@"\b(?:it|this|that|they|soon|later)\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly (string From, string To)[] Conversational =
    [
        ("we will", "we’ll"), ("we are", "we’re"), ("I will", "I’ll"), ("I am", "I’m"),
        ("you will", "you’ll"), ("you are", "you’re"),
    ];
    private static readonly (string From, string To)[] Plain =
    [
        ("in the event that", "if"), ("in order to", "to"), ("with regard to", "about"),
        ("prior to", "before"), ("at this point in time", "at present"),
    ];
    private static readonly (string From, string To)[] Formal =
    [
        ("we’ll", "we will"), ("we'll", "we will"), ("we’re", "we are"), ("we're", "we are"),
        ("I’ll", "I will"), ("I'll", "I will"), ("I’m", "I am"), ("I'm", "I am"),
        ("you’ll", "you will"), ("you'll", "you will"), ("you’re", "you are"), ("you're", "you are"),
        ("with regard to", "regarding"),
    ];

    public static AgentPassage[] Passages(string draft, WritingAgent agent)
    {
        var items = new List<AgentPassage>();
        int start = 0;
        var separator = agent == WritingAgent.Resume ? SectionEnd : LineEnd;
        foreach (Match ending in separator.Matches(draft))
        {
            Add(ending.Index);
            start = ending.Index + ending.Length;
        }
        Add(draft.Length);
        return [.. items];

        void Add(int end)
        {
            if (end > start && !draft.AsSpan(start, end - start).Trim().IsEmpty)
                items.Add(new(start, end - start));
        }
    }

    public static AgentReview Review(WritingAgent agent, string draft, AgentPassage range, long revision, int option)
    {
        string passage = draft.Substring(range.Start, range.Length);
        var review = new AgentReview(revision, range, passage, null, "");
        if (passage.Length > PassageLimit)
            return review with { Feedback = "Review a passage of 4,096 characters or fewer." };
        return agent switch
        {
            WritingAgent.Humanizer => Rewrite(review, option == 0 ? [.. Conversational, .. Plain] : Plain),
            WritingAgent.Paraphraser => Rewrite(review, option == 0 ? Plain : Formal),
            WritingAgent.ReaderReactions => React(review, (ReaderAudience)option),
            WritingAgent.Resume => FormatResume(review, (ResumeSection)option),
            _ => throw new ArgumentOutOfRangeException(nameof(agent)),
        };
    }

    private static AgentReview Rewrite(AgentReview review, (string From, string To)[] phrases)
    {
        var replacement = new System.Text.StringBuilder();
        int start = 0;
        foreach (Match match in ProtectedText.Matches(review.Original))
        {
            replacement.Append(ChangePhrases(review.Original[start..match.Index], phrases));
            replacement.Append(match.Value);
            start = match.Index + match.Length;
        }
        replacement.Append(ChangePhrases(review.Original[start..], phrases));
        string rewritten = replacement.ToString();
        return rewritten == review.Original
            ? review with { Feedback = "No local wording change found for this passage." }
            : review with { Replacement = rewritten, Feedback = "Review the proposed wording before accepting." };
    }

    private static string ChangePhrases(string text, (string From, string To)[] phrases)
    {
        foreach (var (from, to) in phrases)
        {
            // An auxiliary at the end of a clause needs its full form, as in “Yes, I am.”
            string continuation = to.Contains('’') ? @"(?=[^\S\r\n]+\p{L})(?!\s+to\b)" : "";
            text = Regex.Replace(text, $@"(?<![\p{{L}}\p{{N}}'’\-]){Regex.Escape(from)}(?![\p{{L}}\p{{N}}'’\-]){continuation}", match =>
            {
                if (match.Value == from)
                    return to;
                string sentenceCase = char.ToUpperInvariant(from[0]) + from[1..];
                // Other casing may be intentional, including an all-caps label.
                return match.Value == sentenceCase ? char.ToUpperInvariant(to[0]) + to[1..] : match.Value;
            }, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
        return text;
    }

    private static AgentReview React(AgentReview review, ReaderAudience audience)
    {
        string question = audience switch
        {
            ReaderAudience.Teammate => "What should I do next, and who owns it?",
            ReaderAudience.Manager => "What decision or approval do you need from me?",
            ReaderAudience.Customer => "How does this affect me, and is there anything I need to do?",
            _ => throw new ArgumentOutOfRangeException(nameof(audience)),
        };
        Match term = Acronym.Match(review.Original);
        Match reference = VagueReference.Match(review.Original);
        string? unclear = term.Success
            ? $"A reader may need the meaning of “{term.Value}”."
            : reference.Success ? $"Check that the reader can tell what “{reference.Value}” refers to in this passage." : null;
        if (unclear is null && review.Original.Length > 180)
            unclear = "This is a long passage. A reader may need the main request earlier.";
        return Rewrite(review, Plain) with
        {
            Feedback = $"Simulated reaction · {audience}\nPossible question: {question}" +
                (unclear is null ? "" : $"\n{unclear}"),
        };
    }

    private static AgentReview FormatResume(AgentReview review, ResumeSection section)
    {
        string[] fields = section switch
        {
            ResumeSection.Experience => ["Role", "Employer", "Dates", "Achievement"],
            ResumeSection.Education => ["Degree", "Institution", "Dates"],
            ResumeSection.Certification => ["Credential", "Issuer", "Date"],
            _ => throw new ArgumentOutOfRangeException(nameof(section)),
        };
        var facts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in LineEnd.Split(review.Original))
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            int colon = line.IndexOf(':');
            if (colon < 0 || !fields.Contains(line[..colon].Trim(), facts.Comparer) ||
                !facts.TryAdd(line[..colon].Trim(), line[(colon + 1)..].Trim()))
                return review with { Feedback = $"Enter one value per labeled line. Accepted fields: {string.Join(", ", fields)}." };
        }
        string[] missing = fields.Where(field => !facts.TryGetValue(field, out string? value) || value.Length == 0).ToArray();
        var output = new List<string>();
        string heading = string.Join(" — ", fields.Take(2).Select(Value).Where(value => value.Length > 0));
        if (heading.Length > 0)
            output.Add(heading);
        if (Value(fields[2]) is { Length: > 0 } dates)
            output.Add(dates);
        if (section == ResumeSection.Experience && Value("Achievement") is { Length: > 0 } achievement)
            output.Add("• " + achievement);
        return review with
        {
            Replacement = output.Count == 0 ? null : string.Join('\r', output),
            Feedback = missing.Length == 0 ? "Drafted from the supplied facts." : $"Missing facts: {string.Join(", ", missing)}.",
        };

        string Value(string field) => facts.GetValueOrDefault(field, "");
    }
}
