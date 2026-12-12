using System.Text;

namespace WritingAssistant.Engine;

/// <summary>Occurrence decisions belong to one draft snapshot and never leave memory.</summary>
public sealed class DraftReview
{
    private readonly record struct Occurrence(int Start, int End, string Original, string Rule, string Source, string Category);
    private readonly record struct Decision(string Choice, long DismissedAt = 0);
    private Dictionary<Occurrence, Decision> decisions = [];
    private long lastDismissal;

    private static Occurrence Key(Suggestion s) => new(s.Start, s.End, s.Original, s.RuleId, s.Source, s.Category);
    public int DismissalCount => decisions.Values.Count(d => d.DismissedAt > 0);
    public bool HasDismissals => decisions.Values.Any(d => d.DismissedAt > 0);
    public void Clear()
    {
        decisions.Clear();
        lastDismissal = 0;
    }

    // After an edit the checker can change or withdraw a suggestion even if
    // its range still matches. Only keep choices offered on this new snapshot.
    public void Reconcile(IEnumerable<Suggestion> suggestions)
    {
        if (decisions.Count == 0)
            return;
        var retained = new Dictionary<Occurrence, Decision>();
        foreach (var suggestion in suggestions)
        {
            var key = Key(suggestion);
            if (decisions.TryGetValue(key, out var decision) &&
                suggestion.Replacements.Contains(decision.Choice, StringComparer.Ordinal))
                retained[key] = decision;
        }
        decisions = retained;
    }

    public Suggestion? UndoDismissal(IEnumerable<Suggestion> suggestions)
    {
        Suggestion? latest = null;
        long order = 0;
        foreach (var suggestion in suggestions)
        {
            if (decisions.TryGetValue(Key(suggestion), out var decision) && decision.DismissedAt > order &&
                suggestion.Replacements.Contains(decision.Choice, StringComparer.Ordinal))
            {
                latest = suggestion;
                order = decision.DismissedAt;
            }
        }
        if (latest is not null)
        {
            var key = Key(latest);
            decisions[key] = decisions[key] with { DismissedAt = 0 };
        }
        return latest;
    }

    public void RestoreDismissed()
    {
        foreach (var (key, decision) in decisions.ToArray())
        {
            if (decision.DismissedAt > 0)
                decisions[key] = decision with { DismissedAt = 0 };
        }
    }

    // Store the wording, not its position. A recheck may reorder candidates.
    public void Choose(Suggestion s, string replacement)
    {
        if (!s.Replacements.Contains(replacement, StringComparer.Ordinal))
            throw new ArgumentException("Choose an available replacement.", nameof(replacement));
        var key = Key(s);
        decisions[key] = decisions.GetValueOrDefault(key) with { Choice = replacement };
    }

    public int SelectedIndex(Suggestion s)
    {
        if (decisions.TryGetValue(Key(s), out var decision))
            return Math.Max(0, Array.IndexOf(s.Replacements, decision.Choice));
        return 0;
    }

    public string SelectedWording(Suggestion s) => s.Replacements[SelectedIndex(s)];

    public void Dismiss(Suggestion s)
    {
        var key = Key(s);
        if (decisions.GetValueOrDefault(key).DismissedAt == 0)
            decisions[key] = new Decision(SelectedWording(s), ++lastDismissal);
    }

    public bool Includes(Suggestion s, string filter) =>
        decisions.GetValueOrDefault(Key(s)).DismissedAt == 0 &&
        (filter == "all" || (filter == "style"
            ? s.Category is not ("spelling" or "grammar" or "punctuation")
            : s.Category == filter));

    // Validate the entire batch before changing text or decisions. The resulting
    // string is assigned in a single editor operation so native Undo stays atomic.
    public string? Apply(string text, IEnumerable<Suggestion> changes)
    {
        var edits = changes.OrderBy(s => s.Start).ToArray();
        var deltas = new int[edits.Length];
        if (edits.Length == 0)
            return null;
        int cursor = 0;
        var output = new StringBuilder(text.Length);
        for (int i = 0; i < edits.Length; i++)
        {
            var s = edits[i];
            if (s.Start < cursor || !ReviewText.Matches(text, s) ||
                s.Replacements is not { Length: > 0 } || decisions.GetValueOrDefault(Key(s)).DismissedAt > 0 ||
                SelectedWording(s) is not string replacement || replacement == s.Original || !ReviewText.IsValid(replacement))
                return null;
            output.Append(text, cursor, s.Start - cursor).Append(replacement);
            deltas[i] = replacement.Length - (s.End - s.Start);
            cursor = s.End;
        }
        output.Append(text, cursor, text.Length - cursor);
        // Adjacent replacements can cancel each other. No TextChanged
        // event would follow, so leave both the text and decisions alone.
        string corrected = output.ToString();
        if (corrected == text)
            return null;
        var shifted = new Dictionary<Occurrence, Decision>();
        int index = 0, offset = 0;
        foreach (var (item, decision) in decisions.OrderBy(pair => pair.Key.Start))
        {
            while (index < edits.Length && edits[index].End <= item.Start)
            {
                offset += deltas[index++];
            }
            if (index == edits.Length || edits[index].Start >= item.End)
                shifted.Add(item with { Start = item.Start + offset, End = item.End + offset }, decision);
        }
        decisions = shifted;
        return corrected;
    }
}

// All review surfaces use UTF-16 offsets. A matching, well-formed original
// cannot start or end in the middle of a surrogate pair.
internal static class ReviewText
{
    public static bool Matches(string text, Suggestion item) =>
        item.Start >= 0 && item.End > item.Start && item.End <= text.Length &&
        text.AsSpan(item.Start, item.End - item.Start).SequenceEqual(item.Original) &&
        IsValid(item.Original);

    public static bool IsValid(string? value)
    {
        if (value is null)
            return false;
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '\0')
                return false;
            if (!char.IsSurrogate(value[i]))
                continue;
            if (!char.IsSurrogatePair(value, i))
                return false;
            i++;
        }
        return true;
    }
}
