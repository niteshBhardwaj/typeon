using System.Globalization;
using System.Text;

namespace WritingAssistant.Engine;

public sealed record DraftChange(string Text, bool Changed);

public sealed class DraftCorrection
{
    private const int MaximumDiffCells = 250_000;

    private DraftCorrection(ulong revision, string original, string replacement, bool redacted)
    {
        (Revision, Original, Replacement, Redacted) = (revision, original, replacement, redacted);
        (Before, After) = Compare(NormalizeNewlines(original, "\n"), NormalizeNewlines(replacement, "\n"));
    }

    public ulong Revision { get; }
    public string Original { get; }
    public string Replacement { get; }
    public bool Redacted { get; }
    public IReadOnlyList<DraftChange> Before { get; }
    public IReadOnlyList<DraftChange> After { get; }

    public bool Matches(ulong revision, string draft) => Revision == revision && Original == draft;

    public bool CanApply(ulong revision, string draft) => !Redacted && Matches(revision, draft);

    public static DraftCorrection[] Create(ulong revision, string original, IEnumerable<string> alternatives, bool redacted)
    {
        int firstBreak = original.AsSpan().IndexOfAny('\r', '\n');
        string lineEnding = firstBreak < 0 || original[firstBreak] == '\n' ? "\n" :
            firstBreak + 1 < original.Length && original[firstBreak + 1] == '\n' ? "\r\n" : "\r";
        string normalized = NormalizeNewlines(original, lineEnding);
        return alternatives.Where(ReviewText.IsValid)
            .Select(value => NormalizeNewlines(value, lineEnding))
            .Where(value => !string.IsNullOrWhiteSpace(value) && value != normalized)
            .Distinct(StringComparer.Ordinal)
            .Select(value => new DraftCorrection(revision, original, value, redacted)).ToArray();
    }

    private static string NormalizeNewlines(string value, string lineEnding) =>
        value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Replace("\n", lineEnding, StringComparison.Ordinal);

    private static (DraftChange[] Before, DraftChange[] After) Compare(string original, string replacement)
    {
        var (before, after, sameBefore, sameAfter) = Align(original, replacement);
        return (Merge(before, sameBefore), Merge(after, sameAfter));
    }

    public static IEnumerable<(string Removed, string Added, string Common)> Track(string original, string replacement)
    {
        var (before, after, sameBefore, sameAfter) = Align(original.ReplaceLineEndings("\n"), replacement.ReplaceLineEndings("\n"));
        int left = 0, right = 0;
        while (left < before.Length || right < after.Length)
        {
            int oldStart = left, newStart = right;
            while (left < before.Length && !sameBefore[left]) left++;
            while (right < after.Length && !sameAfter[right]) right++;
            string removed = string.Concat(before[oldStart..left]);
            string added = string.Concat(after[newStart..right]);
            int commonStart = left;
            while (left < before.Length && right < after.Length && sameBefore[left] && sameAfter[right])
            {
                left++;
                right++;
            }
            if (left == oldStart && right == newStart) throw new InvalidOperationException("Inconsistent draft alignment.");
            yield return (removed, added, string.Concat(before[commonStart..left]));
        }
    }

    private static (string[], string[], bool[], bool[]) Align(string original, string replacement)
    {
        string[] before = Tokenize(original);
        string[] after = Tokenize(replacement);
        var sameBefore = new bool[before.Length];
        var sameAfter = new bool[after.Length];
        int start = 0, endBefore = before.Length, endAfter = after.Length;
        while (start < endBefore && start < endAfter && before[start] == after[start])
        {
            sameBefore[start] = sameAfter[start] = true;
            start++;
        }
        while (endBefore > start && endAfter > start && before[endBefore - 1] == after[endAfter - 1])
        {
            endBefore--;
            endAfter--;
            sameBefore[endBefore] = sameAfter[endAfter] = true;
        }

        // Bound the alignment work for long, substantially different drafts.
        int rows = endBefore - start, columns = endAfter - start;
        if (rows > 0 && columns > 0 && (long)rows * columns <= MaximumDiffCells)
        {
            var common = new int[rows + 1, columns + 1];
            for (int row = rows - 1; row >= 0; row--)
                for (int column = columns - 1; column >= 0; column--)
                    common[row, column] = before[start + row] == after[start + column] ? 1 + common[row + 1, column + 1] :
                        Math.Max(common[row + 1, column], common[row, column + 1]);

            for (int row = 0, column = 0; row < rows && column < columns;)
            {
                if (before[start + row] == after[start + column])
                {
                    sameBefore[start + row++] = true;
                    sameAfter[start + column++] = true;
                }
                else if (common[row + 1, column] >= common[row, column + 1])
                    row++;
                else
                    column++;
            }
        }

        return (before, after, sameBefore, sameAfter);
    }

    private static string[] Tokenize(string text)
    {
        var tokens = new List<string>();
        var elements = StringInfo.GetTextElementEnumerator(text);
        int start = 0, end = 0;
        bool inWord = false;
        while (elements.MoveNext())
        {
            string element = elements.GetTextElement();
            bool word = Rune.TryGetRuneAt(element, 0, out var rune) && Rune.IsLetterOrDigit(rune);
            if (!word || !inWord)
            {
                if (end > start) tokens.Add(text[start..end]);
                start = end;
            }
            end += element.Length;
            inWord = word;
        }
        if (end > start) tokens.Add(text[start..end]);
        return tokens.ToArray();
    }

    private static DraftChange[] Merge(string[] tokens, bool[] unchanged)
    {
        var spans = new List<DraftChange>();
        var text = new StringBuilder();
        for (int index = 0; index < tokens.Length; index++)
        {
            text.Append(tokens[index]);
            if (index + 1 < tokens.Length && unchanged[index] == unchanged[index + 1]) continue;
            spans.Add(new(text.ToString(), !unchanged[index]));
            text.Clear();
        }
        return spans.ToArray();
    }
}
