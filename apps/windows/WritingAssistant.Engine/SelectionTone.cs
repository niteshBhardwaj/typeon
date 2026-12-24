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
            TonePreset.Professional => "Use a polished, professional tone with plain language. Use complete sentences and avoid slang.",
            TonePreset.Friendly => "Use warm, natural wording. Keep each request equally clear. Use conversational phrasing and natural contractions without inventing familiarity.",
            TonePreset.Direct => "Lead with the main point. Use concise, direct wording without adding pressure. Remove filler and unnecessary hedging.",
            TonePreset.Diplomatic => "Use tactful, respectful wording. Soften the delivery while keeping the request intact. Replace blame with neutral observations.",
            _ => throw new ArgumentOutOfRangeException(nameof(preset)),
        });

    internal static string[] ProtectedPhrases(string text) =>
        EnglishConstraints.Matches(text).Concat(Conditions.Matches(text))
            .OrderBy(match => match.Index).Select(match => match.Value.Trim()).ToArray();

    internal static bool PreservesEnglishConstraints(string original, string candidate, bool keepConditions = true) =>
        EnglishConstraints.Matches(original).Select(Normalize).SequenceEqual(
            EnglishConstraints.Matches(candidate).Select(Normalize), StringComparer.OrdinalIgnoreCase) &&
        (!keepConditions || Conditions.Matches(original).Select(m => m.Value.Trim()).SequenceEqual(
            Conditions.Matches(candidate).Select(m => m.Value.Trim()), StringComparer.OrdinalIgnoreCase));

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
