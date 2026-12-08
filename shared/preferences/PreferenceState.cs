using System.Text.RegularExpressions;

namespace TypeOn.Preferences;

public sealed record WritingOptions(bool Spelling, bool Grammar, bool Punctuation, string[] PersonalWords,
    bool Tone = true, bool Impact = false);

public sealed record WritingPreferences(string Locale, WritingOptions Options, string LanguageMode = "auto");

public sealed record PreferenceChange(Dictionary<string, long> Clock, string? Value);

public sealed record PreferenceState(Dictionary<string, PreferenceChange[]> Entries)
{
    public static readonly (string Locale, string Label)[] Dialects =
    [
        ("en-US", "English (United States)"),
        ("en-GB", "English (United Kingdom)"),
        ("en-CA", "English (Canada)"),
        ("en-AU", "English (Australia)"),
        ("en-IN", "English (India)")
    ];

    public static readonly (string Tag, string Label)[] Languages =
    [
        ("auto", "Detect automatically"),
        ("en", "English"),
        ("fr", "French"),
        ("es", "Spanish"),
        ("ja", "Japanese"),
        ("zh-Hans", "Simplified Chinese"),
        ("cs", "Czech"),
        ("da", "Danish"),
        ("nl", "Dutch"),
        ("fi", "Finnish"),
        ("de", "German"),
        ("hi", "Hindi"),
        ("hu", "Hungarian"),
        ("id", "Indonesian"),
        ("it", "Italian"),
        ("ko", "Korean"),
        ("nb", "Norwegian Bokmål"),
        ("pl", "Polish"),
        ("pt", "Portuguese"),
        ("ro", "Romanian"),
        ("sk", "Slovak"),
        ("sv", "Swedish"),
        ("tl", "Tagalog"),
        ("tr", "Turkish"),
        ("uk", "Ukrainian"),
        ("vi", "Vietnamese")
    ];

    public static PreferenceState Empty() => new(new Dictionary<string, PreferenceChange[]>(StringComparer.Ordinal));

    public WritingPreferences Read() => new(
        ReadValue("dialect") ?? "en-US",
        new(ReadValue("spelling") != "off", ReadValue("grammar") != "off", ReadValue("punctuation") != "off",
            Entries.Keys.Where(key => key.StartsWith("word:", StringComparison.Ordinal))
                .Select(ReadValue).OfType<string>().Order(StringComparer.OrdinalIgnoreCase).ToArray(),
            ReadValue("tone") != "off", ReadValue("impact") == "on"),
        ReadValue("language") ?? "auto");

    public static string? DictionaryKey(string term)
    {
        string trimmed = term.Trim().Replace('’', '\'');
        return trimmed.Length <= 64 && Regex.IsMatch(trimmed, @"\A\p{L}[\p{L}\p{M}]*(?:'\p{L}[\p{L}\p{M}]*)*\z")
            ? "word:" + trimmed.ToLowerInvariant()
            : null;
    }

    public PreferenceState Set(string device, string key, string? value)
    {
        if (!Guid.TryParseExact(device, "N", out _) || !ValidValue(key, value))
            throw new ArgumentException("Invalid preference change.");

        var clock = new Dictionary<string, long>(StringComparer.Ordinal);
        if (Entries.TryGetValue(key, out PreferenceChange[]? previous))
            foreach (var change in previous)
                foreach (var (author, counter) in change.Clock)
                    clock[author] = Math.Max(clock.GetValueOrDefault(author), counter);

        clock[device] = checked(clock.GetValueOrDefault(device) + 1);
        var next = new PreferenceState(new Dictionary<string, PreferenceChange[]>(Entries, StringComparer.Ordinal)
            { [key] = [new(clock, value)] });
        next.Validate();
        return next;
    }

    public PreferenceState Merge(PreferenceState other)
    {
        var entries = new Dictionary<string, PreferenceChange[]>(Entries, StringComparer.Ordinal);
        bool changed = false;
        foreach (var (key, changes) in other.Entries)
        {
            var frontier = new List<PreferenceChange>(entries.GetValueOrDefault(key) ?? []);
            bool updated = false;
            foreach (var change in changes)
            {
                if (frontier.Any(existing => Covers(existing, change) &&
                    (!Covers(change, existing) || Compare(existing, change) <= 0)))
                    continue;
                frontier.RemoveAll(existing => Covers(change, existing));
                frontier.Add(change);
                updated = true;
            }
            if (updated)
            {
                entries[key] = frontier.ToArray();
                changed = true;
            }
        }
        if (!changed)
            return this;
        var merged = new PreferenceState(entries);
        merged.Validate();
        return merged;
    }

    public void Validate()
    {
        if (Entries is null || Entries.Count > 2_007)
            throw new InvalidDataException("The preferences have too many entries or are missing.");
        foreach (var (key, changes) in Entries)
        {
            if (changes is null || changes.Length is < 1 or > 32)
                throw new InvalidDataException("Invalid preference history.");
            foreach (var change in changes)
            {
                if (change?.Clock is null || change.Clock.Count is < 1 or > 32 ||
                    change.Clock.Any(pair => pair.Value <= 0 || !Guid.TryParseExact(pair.Key, "N", out _)) ||
                    !ValidValue(key, change.Value))
                    throw new InvalidDataException("Invalid preference entry.");
            }
        }
    }

    private string? ReadValue(string key) =>
        Entries.TryGetValue(key, out var changes)
            ? changes.Select(change => change.Value).Order(StringComparer.Ordinal).First()
            : null;

    // Concurrent deletions win. An add made after seeing a deletion supersedes it.
    private static int Compare(PreferenceChange left, PreferenceChange right) =>
        StringComparer.Ordinal.Compare(left.Value, right.Value);

    private static bool Covers(PreferenceChange left, PreferenceChange right) =>
        right.Clock.All(pair => left.Clock.GetValueOrDefault(pair.Key) >= pair.Value);

    private static bool ValidValue(string key, string? value)
    {
        if (key == "dialect")
            return Dialects.Any(dialect => dialect.Locale == value);
        if (key == "language")
            return Languages.Any(language => language.Tag == value);
        if (key is "spelling" or "grammar" or "punctuation" or "tone" or "impact")
            return value is "on" or "off";
        if (!key.StartsWith("word:", StringComparison.Ordinal))
            return false;
        return value is null ? DictionaryKey(key[5..]) == key : DictionaryKey(value) == key;
    }
}
