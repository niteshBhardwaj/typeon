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
              | noon|midnight|morning|afternoon|evening|tonight|\d+
              | (?:the|our|your)\s+(?:next\s+)?(?:meeting|call|deadline|appointment|launch|release)
            )
          | (?:even\ if|only\ if|if|unless|provided\ that|as\ long\ as|only\ when|except\ when)\s+[^,.;!?\r\n]+
          | do\ not|must\ not|cannot|can't|never
        )\b
        """,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace);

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
            TonePreset.Professional => "Use a polished, professional tone with plain language.",
            TonePreset.Friendly => "Use warm, natural wording. Keep each request equally clear.",
            TonePreset.Direct => "Lead with the main point. Use concise, direct wording without adding pressure.",
            TonePreset.Diplomatic => "Use tactful, respectful wording. Soften the delivery while keeping the request intact.",
            _ => throw new ArgumentOutOfRangeException(nameof(preset)),
        });

    internal static bool PreservesEnglishConstraints(string original, string candidate) =>
        EnglishConstraints.Matches(original).Select(match => match.Value.Trim()).SequenceEqual(
            EnglishConstraints.Matches(candidate).Select(match => match.Value.Trim()), StringComparer.OrdinalIgnoreCase);
}
