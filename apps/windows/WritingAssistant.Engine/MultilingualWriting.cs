using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TypeOn.Inference;
using TypeOn.Preferences;

namespace WritingAssistant.Engine;

public sealed record WritingRequest(RewriteStyle Style, string? Instruction, string? SourceLocale,
    string? TargetLocale, string Glossary)
{
    public TonePreset? Tone { get; init; }
    public bool Retry { get; init; }
}

public sealed record WritingParagraph(int Number, string Original, string? SourceLocale, string[] Alternatives,
    string? Failure = null, string? Explanation = null);

public sealed record WritingPreview(WritingParagraph[] Paragraphs, string? WholeSelection = null, string? Failure = null,
    VoiceSelection? Voice = null)
{
    public string? Model { get; init; }
    // A second validated, fully assembled selection, including original paragraph separators.
    public string? AlternateSelection { get; init; }
    public int LocalFixCount { get; init; }
    public string? LocalFixSummary { get; init; }
    public static WritingPreview Failed(string code) => new([], Failure: code);
}

public sealed class MultilingualWriting(InferenceClient inference)
{
    public const int ParagraphLimit = 4000;
    public const int SelectionLimit = WritingLanguages.SelectionLimit;
    public const int ParagraphCountLimit = 16;
    public const int GlossaryLimit = 600;
    private static readonly Regex Paragraphs = new(@"[^\r\n\u2028\u2029]+", RegexOptions.CultureInvariant);
    private static readonly Regex ListPrefix = new(@"\A(?:[-*•]|\p{Nd}+[.)])[ \t]+", RegexOptions.CultureInvariant);

    public Task<WritingPreview> Preview(PreferenceAccount account, string key, string selection, ulong revision,
        string preferredLocale, IEnumerable<string> personalWords, WritingRequest options, CancellationToken token) =>
        Preview(selection, revision, preferredLocale, personalWords, options,
            (input, cancel) => inference.Preview(account, key, input, cancel), token);

    public static async Task<WritingPreview> Preview(string selection, ulong revision, string preferredLocale, IEnumerable<string> personalWords,
        WritingRequest options, Func<InferenceRequest, CancellationToken, Task<InferenceAttempt>> send, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (selection.Length > SelectionLimit)
            return WritingPreview.Failed("selection_too_long");
        if (selection.Contains('\ufffc'))
            return WritingPreview.Failed("embedded_object");
        if (ValidateOptions(options, out var glossary) is { } optionFailure)
            return WritingPreview.Failed(optionFailure);

        var parts = ParagraphBodies(selection);
        if (parts.Length == 0)
            return WritingPreview.Failed("empty_selection");
        if (parts.Length > ParagraphCountLimit)
            return WritingPreview.Failed("too_many_paragraphs");
        bool proofreading = options.TargetLocale is null && options.Style == RewriteStyle.Proofread;

        using var checker = new CheckerClient();
        var terms = MatchingTerms(selection, glossary.Concat(personalWords), token);
        var results = new List<WritingParagraph>(parts.Length);
        var usedModels = new HashSet<string>(StringComparer.Ordinal);
        var complete = new StringBuilder(selection.Length);
        int next = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var (start, length) = parts[i];
            string original = selection.Substring(start, length);
            string? detected = options.SourceLocale is null && length <= ParagraphLimit ? Detect(original) : null;
            var (locale, failure) = SourceLanguage(detected, preferredLocale, options);
            string[] alternatives = [];
            if (length > ParagraphLimit)
                failure = "paragraph_too_long";

            if (failure is null && locale is not null)
            {
                string[] protectedTerms = terms.Where(term => ParagraphRewrite.TermCount(original, term) > 0).ToArray();
                string instruction = options.TargetLocale is { } to
                    ? $"Translate this paragraph from {WritingLanguages.Label(locale)} ({locale}) into {WritingLanguages.Label(to)} ({to}). Preserve meaning, names, numbers and links exactly. Return only translated prose. "
                    : (options.Tone is { } tone ? SelectionTone.Instruction(tone) : ParagraphRewrite.Instruction(options.Style, options.Instruction)) +
                        RewriteOutput($"{WritingLanguages.Label(locale)} ({locale})");
                if (protectedTerms.Length != 0)
                    instruction += "Keep these exact terms unchanged: " + JsonSerializer.Serialize(protectedTerms, FidelityJson) + ".";
                if (instruction.Length > 1024)
                    failure = "glossary_too_long";
                else
                {
                    var request = new InferenceRequest(InferenceRequest.Version, Guid.NewGuid(), Guid.NewGuid(), revision,
                        options.TargetLocale is not null ? "translate" : proofreading ? "correct" : "rewrite", locale, original, instruction,
                        TargetLocale: options.TargetLocale);
                    token.ThrowIfCancellationRequested();
                    var outcome = await send(request, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    failure = outcome.Failure;
                    if (outcome.PassageRedacted)
                        failure = "sensitive_passage";
                    else if (outcome.Preview is { } response)
                    {
                        if (outcome.Model is { } model)
                            usedModels.Add(model);
                        string outputLanguage = WritingLanguages.Base(options.TargetLocale ?? locale);
                        bool protectEnglishNames = options.TargetLocale is null && outputLanguage == "en";
                        var candidates = protectEnglishNames && options.Tone == TonePreset.Professional
                            ? response.Alternatives.Select(text => SelectionTone.AlignRequestSpeaker(original, text))
                            : response.Alternatives;
                        alternatives = ParagraphRewrite.Filter(original, candidates, protectedTerms, protectEnglishNames,
                                koreanTranslation: options.TargetLocale is not null && outputLanguage == "ko")
                            .Where(candidate =>
                            {
                                if (protectEnglishNames && !proofreading && !SelectionTone.PreservesEnglishConstraints(
                                    original, candidate, options.Tone is not null || options.Style == RewriteStyle.Shorter))
                                    return false;
                                string? language = Detect(candidate);
                                return MatchesOutput(candidate, language, outputLanguage, options.TargetLocale is not null);
                            }).ToArray();
                        if (alternatives.Length == 0)
                            failure = proofreading && response.Alternatives.All(text => text.Trim() == original)
                                ? "no_corrections" : "details_changed";
                    }
                }
            }

            complete.Append(selection, next, start - next);
            complete.Append(alternatives.FirstOrDefault() ?? original);
            next = start + length;
            if (parts.Length == 1 && alternatives.Length != 0)
                alternatives = alternatives.Select(text => selection[..start] + text + selection[next..]).ToArray();
            results.Add(new(i + 1, original, locale, alternatives, failure));
            if (failure is "api_key" or "api_model" or "api_limit" or "api_unavailable" or "daily_limit" or "rate_limit" or "chatgpt_limit" or "chatgpt_sign_in" or "chatgpt_luna_unavailable" or
                "context_limit" or "policy_changed" or "sensitive_passage" or "forbidden")
            {
                for (int skipped = i + 1; skipped < parts.Length; skipped++)
                    results.Add(new(skipped + 1, selection.Substring(parts[skipped].Start, parts[skipped].Length),
                        options.SourceLocale, [], "not_sent"));
                break;
            }
        }

        complete.Append(selection, next, selection.Length - next);
        bool resolved = results.All(part => part.Alternatives.Length != 0 || part.Failure == "no_corrections");
        return new([.. results], resolved && results.Any(part => part.Alternatives.Length != 0) ? complete.ToString() : null)
        {
            Model = resolved && usedModels.Count > 0 ? string.Join(", ", usedModels.Order(StringComparer.Ordinal)) : null,
        };

        string? Detect(string text) => DetectLanguage(checker, text, revision, preferredLocale);
    }

    internal static bool MatchesOutput(string candidate, string? detected, string expected, bool translated)
    {
        if (detected is not (null or "und") && detected != expected) return false;
        // Short phrases often have no reliable language detection. A changed
        // Korean translation should still include Hangul, including decomposed text.
        return !translated || expected != "ko" || candidate.Any(c => c is
            >= '\uAC00' and <= '\uD7A3' or >= '\u1100' and <= '\u11FF' or
            >= '\u3131' and <= '\u318E' or >= '\uA960' and <= '\uA97C' or
            >= '\uD7B0' and <= '\uD7C6' or >= '\uD7CB' and <= '\uD7FB');
    }

    internal static string[] MatchingTerms(string selection, IEnumerable<string> entries, CancellationToken token)
    {
        var matches = new HashSet<string>(StringComparer.Ordinal);
        foreach (string term in entries)
        {
            token.ThrowIfCancellationRequested();
            if (ParagraphRewrite.TermCount(selection, term) > 0) matches.Add(term);
        }
        return [.. matches];
    }

    internal static string RewriteOutput(string language) =>
        $" Keep the paragraph in {language}. Return only the rewritten prose. ";

    internal static string? ValidateOptions(WritingRequest options, out string[] glossary)
    {
        glossary = [];
        if (options.Glossary.Length > GlossaryLimit)
            return "glossary_too_long";
        glossary = options.Glossary.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (glossary.Length > 20 || glossary.Any(term => term.Length > 64 || term.Any(char.IsControl)))
            return "invalid_glossary";
        if (options.TargetLocale is { } target && !WritingLanguages.CanTranslate(target) ||
            options.SourceLocale is { } source && !WritingLanguages.CanChooseSource(source, options.TargetLocale is not null))
            return "unsupported_language";
        return null;
    }

    internal static (string? Locale, string? Failure) SourceLanguage(string? detected, string preferredLocale, WritingRequest options)
    {
        string? locale = options.SourceLocale ?? WritingLanguages.Resolve(detected, preferredLocale, options.TargetLocale is not null);
        if (locale is null)
            return (null, detected is null or "und" or "mixed" ? "source_uncertain" : "unsupported_language");
        if (options.TargetLocale is { } destination)
        {
            if (options.SourceLocale is null && WritingLanguages.Base(destination) == WritingLanguages.Base(locale))
                return (locale, "source_region_required");
            if (destination == locale)
                return (locale, "same_language");
        }
        else if (!WritingLanguages.CanRewrite(locale))
            return (locale, "unsupported_rewrite_language");
        return (locale, null);
    }

    internal static string? DetectLanguage(CheckerClient checker, string text, ulong revision, string preferredLocale) =>
        checker.Analyze(new(CheckerClient.SupportedSchemaVersion, "writing-preview", "paragraph", revision,
            preferredLocale, text, 1, new(false, false, false, [], false), "auto")).Language;

    private static readonly JsonSerializerOptions FidelityJson = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal static (int Start, int Length)[] ParagraphBodies(string selection) => Paragraphs.Matches(selection)
        .Select(match => Body(selection, match)).Where(span => span.Length > 0).ToArray();

    private static (int Start, int Length) Body(string selection, Match line)
    {
        int start = line.Index;
        int end = start + line.Length;
        while (start < end && char.IsWhiteSpace(selection[start])) start++;
        while (end > start && char.IsWhiteSpace(selection[end - 1])) end--;
        Match prefix = ListPrefix.Match(selection[start..end]);
        return (start + prefix.Length, end - start - prefix.Length);
    }
}
