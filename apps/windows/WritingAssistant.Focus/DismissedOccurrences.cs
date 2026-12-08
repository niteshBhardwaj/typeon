using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace WritingAssistant.Focus;

public sealed class DismissedOccurrences
{
    private const int MaxFields = 32;
    private readonly Dictionary<FieldIdentity, Dismissal> fields = [];

    public void Clear() => fields.Clear();

    public IReadOnlySet<string>? Get(FocusedParagraph paragraph) => Find(paragraph)?.Occurrences;

    public IReadOnlyList<string> LastBatch(FocusedParagraph paragraph) => Find(paragraph)?.Batch ?? [];

    private Dismissal? Find(FocusedParagraph paragraph)
    {
        if (!fields.TryGetValue(paragraph.Field, out var dismissal))
            return null;
        if (dismissal.Digest == Digest(paragraph.Text))
            return dismissal;

        fields.Remove(paragraph.Field);
        return null;
    }

    public void Add(FocusedParagraph paragraph, string occurrence) => AddMany(paragraph, [occurrence]);

    public void AddMany(FocusedParagraph paragraph, IReadOnlyCollection<string> occurrences, bool rememberBatch = false)
    {
        if (occurrences.Count == 0)
            return;
        if (Find(paragraph) is not { } dismissal)
        {
            if (fields.Count == MaxFields)
                fields.Remove(fields.Keys.First());
            fields[paragraph.Field] = dismissal = new(Digest(paragraph.Text));
        }

        dismissal.Add(occurrences, rememberBatch);
    }

    public void RestoreLastBatch(FocusedParagraph paragraph)
    {
        if (!fields.TryGetValue(paragraph.Field, out var dismissal) || dismissal.Digest != Digest(paragraph.Text))
            return;

        dismissal.Restore();
        if (dismissal.Occurrences.Count == 0)
            fields.Remove(paragraph.Field);
    }

    internal static string Digest(string text) => Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(text.AsSpan())));

    internal sealed class Dismissal(string digest)
    {
        public string Digest { get; } = digest;
        public HashSet<string> Occurrences { get; } = new(StringComparer.Ordinal);
        public string[] Batch { get; set; } = [];
        public string? LastInline { get; set; }

        public void Add(IReadOnlyCollection<string> occurrences, bool rememberBatch)
        {
            if (rememberBatch)
                Batch = occurrences.Except(Occurrences, StringComparer.Ordinal).ToArray();
            Occurrences.UnionWith(occurrences);
        }

        public void Restore()
        {
            Occurrences.ExceptWith(Batch);
            Batch = [];
        }
    }
}
