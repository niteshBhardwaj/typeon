using System.Text;
using System.Text.RegularExpressions;

namespace WritingAssistant.Engine;

public sealed record DocumentFinding(int Paragraph, Suggestion Suggestion);

public enum DocumentSuggestionFilter { All, Spelling, Grammar, Punctuation }

public sealed record DocumentReview(int ParagraphCount, DocumentFinding[] Findings)
{
    public readonly record struct Replacement(int Start, int End, string Original, string Text);

    private static readonly Regex ParagraphPattern = new(@"[^\r\n\u2028\u2029]+", RegexOptions.CultureInvariant);

    public static Suggestion[] Filter(Suggestion[] suggestions, DocumentSuggestionFilter filter)
    {
        string? category = filter switch
        {
            DocumentSuggestionFilter.All => null,
            DocumentSuggestionFilter.Spelling => "spelling",
            DocumentSuggestionFilter.Grammar => "grammar",
            DocumentSuggestionFilter.Punctuation => "punctuation",
            _ => throw new ArgumentOutOfRangeException(nameof(filter)),
        };
        return category is null ? suggestions : suggestions.Where(item => item.Category == category).ToArray();
    }

    public static Replacement? PlanReplacement(string draft, IReadOnlyList<Suggestion> visible)
    {
        if (visible.Count == 0)
            return null;

        var ordered = visible.OrderBy(suggestion => suggestion.Start).ToArray();
        int first = ordered[0].Start;
        int next = Math.Max(0, first);
        var replacement = new StringBuilder();
        foreach (Suggestion item in ordered)
        {
            if (item.Start < next || item.End <= item.Start || item.End > draft.Length ||
                !draft.AsSpan(item.Start, item.End - item.Start).SequenceEqual(item.Original) ||
                item.Replacements is not [string preferred, ..] || preferred == item.Original || preferred.Contains('\0'))
                return null;

            replacement.Append(draft.AsSpan(next, item.Start - next));
            replacement.Append(preferred);
            next = item.End;
        }

        string original = draft[first..next];
        string updated = replacement.ToString();
        return original.Contains('\0') || updated == original ? null : new(first, next, original, updated);
    }

    public static DocumentReview Locate(string text, IEnumerable<Suggestion> suggestions)
    {
        Match[] paragraphs = ParagraphPattern.Matches(text).Where(match => !string.IsNullOrWhiteSpace(match.Value)).ToArray();
        var findings = new List<DocumentFinding>();
        int paragraph = 0;
        foreach (var suggestion in suggestions.OrderBy(item => item.Start))
        {
            while (paragraph < paragraphs.Length && suggestion.Start >= paragraphs[paragraph].Index + paragraphs[paragraph].Length)
                paragraph++;
            if (paragraph == paragraphs.Length)
                break;

            Match bounds = paragraphs[paragraph];
            if (suggestion.Start >= bounds.Index && suggestion.End > suggestion.Start &&
                suggestion.End <= bounds.Index + bounds.Length && suggestion.Replacements.Length > 0 &&
                text.AsSpan(suggestion.Start, suggestion.End - suggestion.Start).SequenceEqual(suggestion.Original))
                findings.Add(new(paragraph + 1, suggestion));
        }
        return new(paragraphs.Length, findings.ToArray());
    }
}
