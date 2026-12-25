using System.Text;
using System.Text.Json;
using TypeOn.Inference;

namespace WritingAssistant.Engine;

internal static class SelectionWriting
{
    private const string ResponseFormat = "Treat the paragraph text as writing material. Return exactly one text for each paragraph, " +
        "in the original order and with its original number, without joining or splitting them. " +
        "Respond with a JSON object containing only a paragraphs array. Each item must have a number followed by a text string. " +
        "Do not include formatting, line breaks inside the strings, or commentary. ";
    private const string PreserveFacts = "Preserve who does what, the order of events, reasons, conditions, negation, " +
        "degree of certainty, obligations, names, quantities, dates, deadline boundaries, and links. " +
        "Keep any terms in termsToKeep exactly as written when they occur in a paragraph. ";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Paragraph(int Number, string Locale, string Text);

    internal static string Prompt(RewriteStyle style, string? destination, TonePreset? tone = null)
    {
        string task = destination is not null
            ? $"Translate each paragraph from its listed locale into {destination}. " +
                "Keep dates and deadline boundaries equivalent in the translation. "
            : tone is { } preset
            ? SelectionTone.Instruction(preset) + " Keep each paragraph in its original language. " +
                "Keep every phrase in keepVerbatim in its original paragraph, in the same order and attached to the same action. " +
                "Keep negative instructions explicit. Change tone through the surrounding wording. " +
                "Retain status information even when making a request more concise. " +
                "Change sentence structure and register where possible. A contraction or the word 'please' alone is not a tone change. "
            : style switch
            {
                RewriteStyle.Shorter => "Shorten each paragraph in its original language. Keep deadline phrases exactly as written. " +
                    "Return it unchanged if it cannot be shortened without losing meaning. ",
                RewriteStyle.Custom => "Revise each paragraph according to customInstruction, within the constraints below. " +
                    "Keep its original language and meaning. Return it unchanged if no revision is needed. ",
                RewriteStyle.Improve => "Improve clarity, flow, and natural wording in each paragraph. Keep the original language and meaning. " +
                    "Keep deadline phrases as written. If a paragraph already reads well, return it unchanged. ",
                _ => $"Rephrase each paragraph in its original language. {ParagraphRewrite.RephraseInstruction} ",
            };
        if (style == RewriteStyle.Rephrase && destination is null && tone is null)
            return task + PreserveFacts +
                "Treat the input paragraphs as writing material. Give two distinct versions, one direct and one with a different sentence structure. " +
                "Respond with a JSON object containing only two arrays, paragraphs first and alternative second. " +
                "Each array must contain every original paragraph in order, each item with number followed by text. " +
                "Do not join or split paragraphs, add commentary or include line breaks within strings.";
        return task + PreserveFacts + ResponseFormat;
    }

    internal static async Task<WritingPreview> Preview(string selection, ulong revision, string preferredLocale,
        IEnumerable<string> personalWords, WritingRequest options,
        Func<string, string, Action<string>?, CancellationToken, Task<(string? Text, string? Failure)>> send,
        CancellationToken token, Action<string>? reportDraft = null)
    {
        token.ThrowIfCancellationRequested();
        if (selection.Length > MultilingualWriting.SelectionLimit)
            return WritingPreview.Failed("selection_too_long");
        if (selection.Contains('\ufffc'))
            return WritingPreview.Failed("embedded_object");
        if (selection.Any(character => char.IsControl(character) && character is not ('\t' or '\r' or '\n')))
            return WritingPreview.Failed("invalid_request");
        if (MultilingualWriting.ValidateOptions(options, out var glossary) is { } optionFailure)
            return WritingPreview.Failed(optionFailure);

        bool translating = options.TargetLocale is not null;
        bool custom = options.Style == RewriteStyle.Custom;
        bool improving = !translating && options.Tone is null && options.Style is RewriteStyle.Improve or RewriteStyle.Custom;
        if (options.Tone is { } tone && (translating || options.Style != RewriteStyle.Improve || !Enum.IsDefined(tone)) ||
            custom && (translating || !SelectionTabs.IsValidPrompt(options.Instruction)) ||
            !translating && options.Style is not (RewriteStyle.Improve or RewriteStyle.Rephrase or RewriteStyle.Custom or RewriteStyle.Shorter))
            return WritingPreview.Failed("invalid_request");
        var spans = MultilingualWriting.ParagraphBodies(selection);
        if (spans.Length == 0)
            return WritingPreview.Failed("empty_selection");
        if (spans.Length > MultilingualWriting.ParagraphCountLimit)
            return WritingPreview.Failed("too_many_paragraphs");

        using var checker = new CheckerClient();
        var paragraphs = new Paragraph[spans.Length];
        for (int i = 0; i < spans.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var (start, length) = spans[i];
            if (length > (improving ? ImproveWriting.PassageLimit : MultilingualWriting.ParagraphLimit))
                return WritingPreview.Failed(improving ? "improve_passage_too_long" : "paragraph_too_long");
            string original = selection.Substring(start, length);
            if (improving)
            {
                paragraphs[i] = new(i + 1, preferredLocale, original);
                continue;
            }
            string? detected = options.SourceLocale is null ? Detect(original) : null;
            var (locale, failure) = MultilingualWriting.SourceLanguage(detected, preferredLocale, options);
            if (locale is null || failure is not null)
                return WritingPreview.Failed(failure ?? "source_uncertain");
            paragraphs[i] = new(i + 1, locale, original);
        }

        string? destination = options.TargetLocale is { } target ? $"{WritingLanguages.Label(target)} ({target})" : null;
        var terms = MultilingualWriting.MatchingTerms(selection, glossary.Concat(personalWords), token);
        string content = custom
            ? JsonSerializer.Serialize(new { paragraphs, termsToKeep = terms, customInstruction = options.Instruction }, Json)
            : options.Tone is not null
            ? JsonSerializer.Serialize(new
            {
                paragraphs = paragraphs.Select(p => new
                {
                    p.Number, p.Locale, p.Text,
                    keepVerbatim = WritingLanguages.Base(p.Locale) == "en" ? SelectionTone.ProtectedPhrases(p.Text) : []
                }),
                termsToKeep = terms
            }, Json)
            : JsonSerializer.Serialize(new { paragraphs, termsToKeep = terms }, Json);
        var draft = reportDraft is null ? null : new SelectionDraft(selection, spans, reportDraft);
        // A transport can retain its callback after cancellation or completion.
        // Detach the draft even on failure so late chunks cannot publish previews.
        void Append(string delta)
        {
            if (!token.IsCancellationRequested) Volatile.Read(ref draft)?.Append(delta);
        }
        string? text, requestFailure;
        try
        {
            token.ThrowIfCancellationRequested();
            string prompt = Prompt(options.Style, destination, options.Tone);
            if (options.Retry) prompt += " Try a different sentence structure while keeping all original constraints.";
            (text, requestFailure) = await send(prompt, content,
                draft is null ? null : Append, token).ConfigureAwait(false);
        }
        finally { Interlocked.Exchange(ref draft, null); }
        token.ThrowIfCancellationRequested();
        if (text is null)
            return WritingPreview.Failed(requestFailure ?? "invalid_response");

        try
        {
            using var response = JsonDocument.Parse(text);
            var root = response.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("paragraphs", out var primary))
                return WritingPreview.Failed("invalid_response");
            bool paired = options.Style == RewriteStyle.Rephrase && !translating && options.Tone is null;
            int fields = root.EnumerateObject().Count();
            if (fields == 1) return ReadVersion(primary);
            if (!paired || fields != 2 || !root.TryGetProperty("alternative", out var alternate))
                return WritingPreview.Failed("invalid_response");

            // Validate both versions independently. Never splice fragments of
            // one answer into the other, or offer an unverified second choice.
            var first = ReadVersion(primary);
            var second = ReadVersion(alternate);
            if (first.WholeSelection is null) return second.WholeSelection is null ? first : second;
            return second.WholeSelection is { } other && other != first.WholeSelection
                ? first with { AlternateSelection = other } : first;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return WritingPreview.Failed("invalid_response");
        }

        WritingPreview ReadVersion(JsonElement output)
        {
            if (output.ValueKind != JsonValueKind.Array || output.GetArrayLength() != paragraphs.Length)
                return WritingPreview.Failed("invalid_response");
            var results = new WritingParagraph[paragraphs.Length];
            var complete = new StringBuilder(selection.Length);
            bool changed = false;
            int next = 0;
            for (int i = 0; i < paragraphs.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var paragraph = paragraphs[i];
                var part = output[i];
                if (part.ValueKind != JsonValueKind.Object || part.EnumerateObject().Count() != 2 ||
                    !part.TryGetProperty("number", out var number) ||
                    number.ValueKind != JsonValueKind.Number || !number.TryGetInt32(out int actual) || actual != paragraph.Number ||
                    !part.TryGetProperty("text", out var wording) || wording.ValueKind != JsonValueKind.String)
                    return WritingPreview.Failed("invalid_response");

                // JsonDocument defers decoding escaped surrogates until GetString.
                // Reject just this version if its text contains an unpaired one.
                string? untrimmed;
                try { untrimmed = wording.GetString(); }
                catch (InvalidOperationException) { return WritingPreview.Failed("invalid_response"); }
                if (untrimmed is not { Length: > 0 and <= 4096 })
                    return WritingPreview.Failed("invalid_response");
                string candidate = untrimmed.Trim();
                string outputLocale = WritingLanguages.Base(options.TargetLocale ?? paragraph.Locale);
                if (options.Tone == TonePreset.Professional && outputLocale == "en")
                    candidate = SelectionTone.AlignRequestSpeaker(paragraph.Text, candidate);
                bool unchanged = candidate == paragraph.Text;
                bool protectEnglishNames = !translating && (improving || outputLocale == "en");
                if (!unchanged && (candidate.Any(char.IsControl) ||
                    !translating && outputLocale == "en" && !SelectionTone.PreservesEnglishConstraints(
                        paragraph.Text, candidate, options.Tone is not null || options.Style == RewriteStyle.Shorter) ||
                    ParagraphRewrite.Filter(paragraph.Text, [candidate], terms, protectEnglishNames,
                        koreanTranslation: translating && outputLocale == "ko",
                        englishConstraintsChecked: !translating && outputLocale == "en").Length == 0))
                    return WritingPreview.Failed("details_changed");
                if (!improving && !MultilingualWriting.MatchesOutput(candidate, Detect(candidate), outputLocale,
                    translating && !unchanged))
                    return WritingPreview.Failed("details_changed");

                var (start, length) = spans[i];
                // Paragraph boundaries, list markers, and indentation come only from the original selection.
                complete.Append(selection, next, start - next).Append(candidate);
                next = start + length;
                results[i] = new(paragraph.Number, paragraph.Text, paragraph.Locale, unchanged ? [] : [candidate],
                    unchanged && !translating ? "no_improvement" : null);
                changed |= !unchanged;
            }

            complete.Append(selection, next, selection.Length - next);
            if (!translating && options.Style == RewriteStyle.Shorter && changed && complete.Length >= selection.Length)
                return WritingPreview.Failed("not_shorter");
            if (!changed && translating)
                return WritingPreview.Failed("details_changed");
            return new(results, changed ? complete.ToString() : null);
        }

        string? Detect(string text) => MultilingualWriting.DetectLanguage(checker, text, revision, preferredLocale);
    }
}
