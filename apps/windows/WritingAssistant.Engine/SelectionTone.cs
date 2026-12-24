using System.Text.RegularExpressions;
using TypeOn.Preferences;

namespace WritingAssistant.Engine;

public enum TonePreset { Professional, Friendly, Direct, Diplomatic }

public sealed record SelectionTone(ToneFinding[] Findings, string? DiplomaticRewrite = null)
{
    public const int ReadLimit = 4000; // Up to 2,000 Unicode characters, including surrogate pairs.
    private static readonly Regex EnglishConstraints = new(
        """
        \b(?:
            (?:no\ later\ than|on\ or\ before|by|before|after|on|until)\s+(?:(?:next|this)\s+)?
            (?:
                (?:today|tomorrow|monday|tuesday|wednesday|thursday|friday|saturday|sunday)
                (?:\s+(?:morning|afternoon|evening|night))?
              | noon|midnight|morning|afternoon|evening|tonight|\d+(?::\d{2})?(?:\s*[ap]\.?m)?
              | (?:the|our|your)\s+(?:next\s+)?(?:meeting|call|deadline|appointment|launch|release)
            )
          | \d{1,2}(?::\d{2})?\s*[ap]\.?m
          | (?:do|does|did|must|can|will|would|should|could|may|might|is|are|was|were|have|has|had)\s+not
          | cannot|(?:do|does|did|must|ca|wo|would|should|could|might|is|are|was|were|have|has|had)n['’]t|never|not
        )\b
        """,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace);
    private static readonly Regex Conditions = new(
        @"\b(?:even if|only if|if|unless|provided that|as long as|only when|except when)\s+[^,.;!?\r\n]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Meridiem = new(@"(?<=\d)\s*([ap])\.?m\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static SelectionTone Analyze(string passage, ulong revision, WritingPreferences preferences)
    {
        if (!preferences.Options.Tone || passage.Trim().EnumerateRunes().Take(2001).Count() > 2000)
            return new([]);

        using var checker = new CheckerClient();
        var result = checker.Analyze(new(CheckerClient.SupportedSchemaVersion, "selection", "tone", revision,
            preferences.Locale, passage, 1, preferences.Options, preferences.LanguageMode) { SelectionToneOnly = true });

        string? diplomatic = null;
        if (result.Suggestions is [{ RuleId: "delivery.diplomatic-request", Replacements: [var rewrite] } fix] &&
            passage.AsSpan(0, fix.Start).Trim().IsEmpty && passage.AsSpan(fix.End).Trim().IsEmpty)
            diplomatic = string.Concat(passage.AsSpan(0, fix.Start), rewrite, passage.AsSpan(fix.End));

        return new(result.Tones ?? [], diplomatic);
    }

    internal static string Instruction(TonePreset preset) =>
        "Rewrite only the selected wording to change its tone. Preserve the meaning, roles, obligations, negation, conditions, " +
        "deadlines including before/by/after, names, numbers and links. " + (preset switch
        {
            TonePreset.Professional => "Use formal business correspondence. Lead with the purpose or status. Express requests in complete declarative sentences such as 'I would like to request …' using the original speaker and number. Avoid bare commands, contractions and casual greetings.",
            TonePreset.Friendly => "Write as a warm peer. Use conversational vocabulary and natural contractions. Frame a request as a personal question where appropriate. Avoid bureaucratic wording, invented gratitude or new familiarity.",
            TonePreset.Direct => "Lead with the requested action using an imperative verb, then give any necessary status or context. For statements lead with the conclusion. Use short sentences without greetings, hedging or added pressure.",
            TonePreset.Diplomatic => "Use tactful, respectful wording. Describe unresolved issues without blame. Use an indirect construction such as 'Would you be able to …?' or 'It would be helpful …' for requests. Avoid casual 'Could you …?' and bare commands. Keep responsibility, firm requirements and deadlines intact.",
            _ => throw new ArgumentOutOfRangeException(nameof(preset)),
        });

    public static string PreviewLabel(TonePreset requested, SelectionTone? analysis)
    {
        string heading = $"{requested} preview";
        if (analysis is null) return heading;
        var labels = analysis.Findings.Select(f => f.Label).Distinct().ToArray();
        return labels.Length == 0 ? $"{heading} · No clear tone detected" :
            $"{heading} · Detected: {string.Join(", ", labels)}";
    }

    // A polite request opener is not a prerequisite. Skip only its "if" so
    // later conditions in the same sentence are still independently checked.
    private static readonly Regex PoliteOpener = new(
        @"((?:^|(?<=[.!?]))\s*it would be helpful )if(?= you could\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static MatchCollection ConditionPhrases(string text) =>
        Conditions.Matches(PoliteOpener.Replace(text, "$1  "));

    private static readonly Regex PersonalRequest = new(
        @"(^|(?<=[.!?])\s+)(I|We)(?= would like to request\b)", RegexOptions.CultureInvariant);

    internal static string AlignRequestSpeaker(string source, string candidate)
    {
        // Correct only a generated request formula with one unambiguous
        // first-person narrator. Leave reported speech and mixed voices alone.
        if (source.IndexOfAny(['"', '“', '”']) >= 0 || candidate.IndexOfAny(['"', '“', '”']) >= 0)
            return candidate;
        bool plural = source.StartsWith("We ", StringComparison.Ordinal);
        if (!plural && !source.StartsWith("I ", StringComparison.Ordinal)) return candidate;
        if (Regex.IsMatch(source, plural ? @"\b(I|me|my|mine)\b" : @"\b(we|our|us|ours)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return candidate;
        return PersonalRequest.Replace(candidate, plural ? "$1We" : "$1I");
    }

    internal static string[] ProtectedPhrases(string text) =>
        EnglishConstraints.Matches(text).Concat(ConditionPhrases(text))
            .OrderBy(match => match.Index).Select(match => match.Value.Trim()).ToArray();

    internal static bool PreservesEnglishConstraints(string original, string candidate, bool keepConditions = true) =>
        EnglishConstraints.Matches(original).Select(Normalize).SequenceEqual(
            EnglishConstraints.Matches(candidate).Select(Normalize), StringComparer.OrdinalIgnoreCase) &&
        (!keepConditions || ConditionPhrases(original).Select(m => m.Value.Trim()).SequenceEqual(
            ConditionPhrases(candidate).Select(m => m.Value.Trim()), StringComparer.OrdinalIgnoreCase));

    private static string Normalize(Match match)
    {
        string value = match.Value.ToLowerInvariant().Replace('’', '\'');
        return value switch
        {
            "can't" or "cannot" => "can not",
            "won't" => "will not",
            _ when value.EndsWith("n't", StringComparison.Ordinal) => value[..^3] + " not",
            _ => Meridiem.Replace(value, "$1m")
        };
    }
}
