using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TypeOn.Inference;
using TypeOn.Preferences;

namespace WritingAssistant.Engine;

public enum RewriteStyle { Improve, Rephrase, Shorter, Formal, Friendly, Custom, PersonalMessage, PersonalDocument, Proofread }

public sealed record ParagraphRewriteResult(string[] Alternatives, string? Failure = null, VoiceSelection? Voice = null);

public sealed class ParagraphRewrite(InferenceClient inference)
{
    public const int CustomLimit = 800;
    private const string Preserve = "Rewrite one paragraph. Preserve the meaning and keep every name and number exactly as written. ";
    private static readonly Regex Numbers = new(
        @"[+\-\u2212]?(?:\p{Sc}[\u00a0\u202f ]?)?\p{N}+(?:(?:[.,:/\-\u2010\u2011]|\u00a0|\u202f)\p{N}+| (?=\p{Nd}{3}(?!\p{Nd}))\p{Nd}{3})*(?:[\u00a0\u202f ]?[%‰])?",
        RegexOptions.CultureInvariant);
    private static readonly Regex Words = new(@"\p{L}[\p{L}\p{M}\p{N}]*(?:['’\-\u2010\u2011][\p{L}\p{M}\p{N}]+)*",
        RegexOptions.CultureInvariant);
    private static readonly Regex Links = new(@"https?://[^\s<>""\[\]]+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex PronounContractions = new(
        @"\A(?:I['’](?:m|ll|ve|d)|(?:we|you|they)['’](?:re|ll|ve|d)|(?:he|she|it|that|there|who)['’](?:s|ll|d))\z",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly HashSet<string> CommonOpeners = new(StringComparer.Ordinal)
    {
        "A", "After", "An", "And", "As", "At", "But", "Could", "For", "From", "He", "Here", "Hi", "Hello", "I", "If", "In",
        "It", "On", "Our", "Please", "She", "That", "The", "Their", "There", "These", "They", "This", "To", "We",
        "What", "When", "Where", "Which", "Who", "With", "Would", "You", "Your",
    };

    public async Task<ParagraphRewriteResult> Preview(PreferenceAccount account, string key, string passage,
        ulong revision, string locale, RewriteStyle style, string? custom, CancellationToken token, VoiceSelection? voice = null)
    {
        if (style is RewriteStyle.PersonalMessage or RewriteStyle.PersonalDocument)
        {
            var audience = style == RewriteStyle.PersonalMessage ? VoiceAudience.Message : VoiceAudience.Document;
            if (voice?.Audience != audience) return new([], "voice_unavailable");
        }
        else if (voice is not null) return new([], "invalid_request");
        var input = new InferenceRequest(InferenceRequest.Version, Guid.NewGuid(), Guid.NewGuid(), revision,
            style == RewriteStyle.Proofread ? "correct" : "rewrite",
            locale, passage, voice is null ? Instruction(style, custom) : "", voice);
        InferenceAttempt outcome = await inference.Preview(account, key, input, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (outcome.Preview is not { } preview)
            return new([], outcome.Failure);
        if (outcome.PassageRedacted)
            return new([], "sensitive_passage");
        if (style == RewriteStyle.Proofread && preview.Alternatives.All(text => text.Trim() == passage.Trim()))
            return new([], "no_corrections");
        string[] accepted = Filter(passage, preview.Alternatives);
        if (style != RewriteStyle.Proofread && WritingLanguages.Base(locale) == "en")
            accepted = accepted.Where(text => SelectionTone.PreservesEnglishConstraints(
                passage, text, style is RewriteStyle.Shorter or RewriteStyle.Friendly)).ToArray();
        token.ThrowIfCancellationRequested();
        return accepted.Length == 0 ? new([], "details_changed") : new(accepted, Voice: voice);
    }

    internal const string ProofreadInstruction = "Correct only spelling, grammar, punctuation and capitalization. Preserve wording wherever possible, plus meaning, voice, actors, roles, conditions, deadlines, names, amounts and links. If there is no error, return the original.";
    internal const string RephraseInstruction = "Use different phrasing while retaining the original detail, responsibilities, and strength of obligations. " +
        "Keep deadline phrases exactly as written, including words such as before, by, or after.";

    internal static string Instruction(RewriteStyle style, string? custom) => style == RewriteStyle.Proofread ? ProofreadInstruction : Preserve + (style switch
    {
        RewriteStyle.Improve => "Make the writing clearer and easier to read.",
        RewriteStyle.Rephrase => RephraseInstruction,
        RewriteStyle.Shorter => "Make it shorter while retaining the essential detail.",
        RewriteStyle.Formal => "Use a formal, professional tone.",
        RewriteStyle.Friendly => "Use a friendly, natural tone.",
        RewriteStyle.Custom when !string.IsNullOrWhiteSpace(custom) && custom.Trim().Length <= CustomLimit => custom.Trim(),
        _ => throw new ArgumentException("Enter a custom instruction up to 800 characters.", nameof(custom)),
    });

    internal static string[] Filter(string source, IEnumerable<string> alternatives,
        IEnumerable<string>? protectedTerms = null, bool checkCapitalizedNames = true, bool koreanTranslation = false,
        bool englishConstraintsChecked = false)
    {
        string[] numbers = Numbers.Matches(source).Select(match => match.Value).ToArray();
        string[] names = checkCapitalizedNames ? ProtectedNames(source, englishConstraintsChecked) : [];
        string[] links = LinkValues(source);
        var terms = protectedTerms?.Select(term => (Term: term, Count: TermCount(source, term))).ToArray() ?? [];
        return alternatives.Select(text => text.Trim())
            .Where(text => text.Length is > 0 and <= 4096 && text != source &&
                text.IndexOfAny(['\r', '\n', '\t', '\u2028', '\u2029']) < 0 &&
                Numbers.Matches(text).Select(match => match.Value).SequenceEqual(numbers, StringComparer.Ordinal) &&
                LinkValues(text).SequenceEqual(links, StringComparer.Ordinal) &&
                NamesRemain(names, text, source) &&
                terms.All(term => TermCount(text, term.Term, koreanTranslation) == term.Count))
            .Distinct(StringComparer.Ordinal).ToArray();
    }

    internal static int TermCount(string text, string term, bool koreanTranslation = false)
    {
        if (string.IsNullOrEmpty(term)) return 0;
        // Literal dictionary entries need no per-word regex. Inspect complete
        // Unicode scalars on both sides, including non-BMP letters and marks.
        int count = 0, offset = 0;
        while (offset <= text.Length - term.Length)
        {
            int start = text.IndexOf(term, offset, StringComparison.Ordinal);
            if (start < 0) break;
            int end = start + term.Length;
            if (IsWordAt(start - 1) || IsWordAt(end) && !(koreanTranslation && HasParticle(end)))
            {
                offset = start + 1;
                continue;
            }
            count++;
            offset = end;
        }
        return count;

        // Korean particles attach to a name without a space. Require the
        // entire suffix to be a known particle and retain the literal name.
        bool HasParticle(int index)
        {
            int limit = index;
            while (limit < text.Length && limit - index < 3 && text[limit] is >= '가' and <= '힣')
                limit++;
            return !IsWordAt(limit) && text.AsSpan(index, limit - index) is
                "은" or "는" or "이" or "가" or "을" or "를" or "의" or "에" or "에서" or
                "에게" or "에게서" or "한테" or "께" or "께서" or "와" or "과" or "도" or
                "만" or "로" or "으로" or "부터" or "까지" or "보다" or "처럼";
        }

        bool IsWordAt(int index)
        {
            if ((uint)index >= (uint)text.Length) return false;
            if (index > 0 && char.IsSurrogatePair(text, index - 1)) index--;
            return Rune.TryGetRuneAt(text, index, out var rune) &&
                (rune.Value == '_' || Rune.IsLetter(rune) || Rune.IsNumber(rune) ||
                 Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or
                     UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark);
        }
    }

    private static string[] LinkValues(string text) =>
        Links.Matches(text).Select(link => link.Value.TrimEnd('.', ',', ';', '!', '?')).ToArray();

    private static string[] ProtectedNames(string text, bool englishConstraintsChecked)
    {
        var names = new List<string>();
        Match? previous = null;
        foreach (Match word in Words.Matches(text))
        {
            string token = word.Value;
            // SelectionTone already requires equivalent negation. Keep standalone names like "Do" protected.
            bool negation = englishConstraintsChecked && (token is "Don't" or "Don’t" ||
                token == "Do" && Regex.IsMatch(text.AsSpan(word.Index + word.Length), @"^\s+not\b"));
            if (negation || !token.Any(char.IsUpper) || CommonOpeners.Contains(token) || PronounContractions.IsMatch(token))
            {
                previous = null;
                continue;
            }
            if (previous is { } before && text.AsSpan(before.Index + before.Length, word.Index - before.Index - before.Length)
                    .Trim().IsEmpty)
                names[^1] = names[^1] + " " + token;
            else
                names.Add(token);
            previous = word;
        }
        return [.. names];
    }

    private static bool NamesRemain(string[] names, string text, string source)
    {
        var words = Words.Matches(text);
        int next = 0;
        foreach (string name in names)
        {
            string[] parts = name.Split(' ');
            while (next <= words.Count - parts.Length && !MatchesAt(next, parts))
                next++;
            if (next > words.Count - parts.Length)
                return false;
            next += parts.Length;
        }
        return true;

        bool MatchesAt(int start, string[] parts)
        {
            for (int i = 0; i < parts.Length; i++)
            {
                Match part = words[start + i];
                if (part.Value != parts[i] && !(parts.Length == 1 && start == 1 &&
                    words[0].Value.Equals("Please", StringComparison.OrdinalIgnoreCase) &&
                    parts[i] is "Deliver" or "Send" or "Review" or "Confirm" or "Share" or "Check" &&
                    source.TrimStart().StartsWith(parts[i] + " ", StringComparison.Ordinal) &&
                    part.Value == parts[i].ToLowerInvariant()))
                    return false;
                if (i > 0)
                {
                    Match previous = words[start + i - 1];
                    int end = previous.Index + previous.Length;
                    if (!text.AsSpan(end, part.Index - end).Trim().IsEmpty)
                        return false;
                }
            }
            return true;
        }
    }
}
