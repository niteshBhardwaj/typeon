using TypeOn.Preferences;

namespace WritingAssistant.Engine;

public static class LocalWriting
{
    public const int PassageLimit = TypeOn.Inference.WritingLanguages.SelectionLimit;

    public static bool Supports(SelectionAction action) =>
        action is SelectionAction.Improve or SelectionAction.Proofread or SelectionAction.Shorten;

    public static WritingPreview Preview(string passage, ulong revision, WritingPreferences preferences, SelectionAction action)
    {
        if (!Supports(action) || string.IsNullOrWhiteSpace(passage))
            return WritingPreview.Failed("invalid_request");
        if (passage.Length > PassageLimit)
            return WritingPreview.Failed("local_passage_too_long");
        if (!ReviewText.IsValid(passage))
            return WritingPreview.Failed("invalid_request");

        try
        {
            using var checker = new CheckerClient();
            var request = new AnalysisRequest(CheckerClient.SupportedSchemaVersion, "local", "preview", revision,
                preferences.Locale, passage, 1, preferences.Options, preferences.LanguageMode);
            return BuildPreview(checker, request, action);
        }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException or DllNotFoundException or
            EntryPointNotFoundException or BadImageFormatException or NotSupportedException or System.Text.Json.JsonException)
        {
            return WritingPreview.Failed("local_checker_unavailable");
        }
    }

    private static WritingPreview BuildPreview(CheckerClient checker, AnalysisRequest request, SelectionAction action)
    {
        string passage = request.Text;
        var changes = checker.Analyze(request).Suggestions.Where(s => action switch
        {
            SelectionAction.Proofread => s.Category is "grammar" or "spelling" or "punctuation",
            SelectionAction.Shorten => s.Category == "clarity" && s.Replacements[0].Length < s.Original.Length,
            _ => s.Category is "grammar" or "spelling" or "punctuation" or "clarity" or "fluency" or "consistency" or "vocabulary",
        }).ToArray();
        string? updated = new DraftReview().Apply(passage, changes);
        if (updated == passage || string.IsNullOrWhiteSpace(updated))
            return new([new(1, passage, request.Locale, [], "no_improvement")]) { Model = "Local Rust engine" };

        // A repaired word can expose a phrase such as "due to the fact that".
        // Check only phrases overlapping repairs, never spelling on its own output.
        // Spelling can expose a duplicate that in turn hides a clarity phrase.
        // Each pass maps only the preceding edits, in that version's offsets.
        // The compact button counts original issues. Follow-up edits only
        // refine those same ranges and remain in the detailed summary.
        int initialCount = changes.Length;
        var previous = changes;
        int followUps = action == SelectionAction.Improve ? 2 : request.Preferences?.Grammar == true ? 1 : 0;
        for (int pass = 0; pass < followUps && updated.Length <= PassageLimit && previous.Any(CanExposePhrase); pass++)
        {
            var next = checker.Analyze(request with { Text = updated, Preferences = request.Preferences! with { Tone = false, Impact = false } });
            var related = RelatedFixes(previous, next.Suggestions, action).ToArray();
            if (related.Length == 0) break;
            var final = new DraftReview().Apply(updated, related);
            if (string.IsNullOrWhiteSpace(final) || final == passage || final == updated) break;
            updated = final;
            previous = related;
            changes = [.. changes, .. related];
        }

        var explanation = string.Join(" ", changes.Select(c => c.Explanation).Distinct().Take(3));
        string categories = string.Join(", ", changes.Select(c => c.Category).Distinct());
        return new([new(1, passage, request.Locale, [updated], Explanation: explanation)], updated)
            {
                Model = "Local Rust engine",
                LocalFixCount = initialCount,
                LocalFixSummary = $"{changes.Length} {(changes.Length == 1 ? "fix" : "fixes")} · {categories}"
            };
    }

    private static bool CanExposePhrase(Suggestion edit) =>
        edit.Category == "spelling" || edit.RuleId == "grammar.repeated-word";

    private static IEnumerable<Suggestion> RelatedFixes(Suggestion[] edits, Suggestion[] candidates, SelectionAction action)
    {
        // Both checker responses are ordered and disjoint. Map the repaired
        // words to their new UTF-16 offsets, accounting for every prior edit.
        int delta = 0, index = 0;
        foreach (var edit in edits)
        {
            int start = edit.Start + delta;
            int end = start + edit.Replacements[0].Length;
            delta = end - edit.End;
            if (!CanExposePhrase(edit) || start == end) continue;
            while (index < candidates.Length && candidates[index].End <= start) index++;
            if (index == candidates.Length) yield break;
            var candidate = candidates[index];
            if (candidate.Start > start || candidate.End < end || candidate.Original.Length == end - start) continue;
            if (candidate.Category == "grammar" || action == SelectionAction.Improve && candidate.Category == "clarity")
                yield return candidate;
            index++;
        }
    }
}
