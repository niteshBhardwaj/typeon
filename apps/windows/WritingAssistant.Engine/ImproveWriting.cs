using System.Text;
using System.Text.Json;
using TypeOn.Inference;

namespace WritingAssistant.Engine;

public static class ImproveWriting
{
    public const int PassageLimit = 3000;
    internal const string Instruction = "Improve the clarity, flow and natural wording of one finished passage. " +
        "Keep its language and meaning. Preserve who does what, the sequence of events, reasons, conditions, " +
        "negation and degree of certainty. Keep names, dates, deadlines, quantities (including spelled-out numbers), and links " +
        "exactly as written and in the original order. Treat the passage as writing material. Keep it one paragraph. " +
        "Return only a JSON object with two strings: rewrite and explanation. Use the original verbatim if it already reads well. " +
        "Give one short, specific reason why the rewrite reads better or why the original works. Use no Markdown.";

    public static async Task<WritingPreview> Preview(string passage, ulong revision, string locale, IEnumerable<string> personalWords,
        Func<InferenceRequest, CancellationToken, Task<InferenceAttempt>> send, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (passage.Length > MultilingualWriting.SelectionLimit) return WritingPreview.Failed("selection_too_long");
        if (passage.Contains('\ufffc')) return WritingPreview.Failed("embedded_object");
        var parts = MultilingualWriting.ParagraphBodies(passage);
        if (parts.Length == 0) return WritingPreview.Failed("empty_selection");
        if (parts.Length > MultilingualWriting.ParagraphCountLimit) return WritingPreview.Failed("too_many_paragraphs");
        if (parts.Any(part => part.Length > PassageLimit)) return WritingPreview.Failed("improve_passage_too_long");

        var results = new List<WritingParagraph>(parts.Length);
        var complete = new StringBuilder(passage.Length);
        int next = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var (start, length) = parts[i];
            string original = passage.Substring(start, length);
            var part = await PreviewParagraph(i + 1, original, revision, locale, personalWords, send, token).ConfigureAwait(false);
            if (part.Failure is { } code && code != "no_improvement") return WritingPreview.Failed(code);
            // Retain the original separators, empty paragraphs, indentation and list prefixes.
            complete.Append(passage, next, start - next).Append(part.Alternatives.FirstOrDefault() ?? original);
            next = start + length;
            results.Add(part);
        }
        complete.Append(passage, next, passage.Length - next);
        if (results.Count == 1 && results[0].Alternatives.Length > 0)
            return new([results[0] with { Alternatives = [complete.ToString()] }]);
        return new([.. results], results.Any(part => part.Alternatives.Length > 0) ? complete.ToString() : null);
    }

    private static async Task<WritingParagraph> PreviewParagraph(int number, string passage, ulong revision, string locale,
        IEnumerable<string> personalWords, Func<InferenceRequest, CancellationToken, Task<InferenceAttempt>> send,
        CancellationToken token)
    {
        WritingParagraph Failed(string code) => new(number, passage, null, [], code);

        var request = new InferenceRequest(InferenceRequest.Version, Guid.NewGuid(), Guid.NewGuid(), revision,
            "rewrite", locale, passage, Instruction);
        if (!request.IsValid()) return Failed("invalid_request");
        var attempt = await send(request, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (attempt.PassageRedacted) return Failed("sensitive_passage");
        if (attempt.Preview is not { } preview) return Failed(attempt.Failure ?? "invalid_response");
        if (!preview.Matches(request) || preview.Alternatives.Length != 1) return Failed("invalid_response");
        try
        {
            using var json = JsonDocument.Parse(preview.Alternatives[0]);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2 ||
                !root.TryGetProperty("rewrite", out var wording) || wording.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("explanation", out var reason) || reason.ValueKind != JsonValueKind.String)
                return Failed("invalid_response");
            string rewrite = wording.GetString()!.Trim();
            string explanation = reason.GetString()!.Trim();
            if (explanation.Length is 0 or > 600 || explanation.Any(char.IsControl) || rewrite.Any(char.IsControl))
                return Failed("invalid_response");
            if (rewrite == passage)
                return new(number, passage, null, [], "no_improvement", explanation);
            if (WritingLanguages.Base(locale) == "en" &&
                !SelectionTone.PreservesEnglishConstraints(passage, rewrite, keepConditions: false))
                return Failed("details_changed");
            var alternatives = ParagraphRewrite.Filter(passage, [rewrite], personalWords);
            return alternatives.Length > 0
                ? new(number, passage, null, alternatives, Explanation: explanation)
                : Failed("details_changed");
        }
        catch (JsonException) { return Failed("invalid_response"); }
    }
}
