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

        AnalysisResult result;
        try
        {
            using var checker = new CheckerClient();
            result = checker.Analyze(new(CheckerClient.SupportedSchemaVersion, "local", "preview", revision,
                preferences.Locale, passage, 1, preferences.Options, preferences.LanguageMode));
        }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException or DllNotFoundException or
            EntryPointNotFoundException or BadImageFormatException or NotSupportedException or System.Text.Json.JsonException)
        {
            return WritingPreview.Failed("local_checker_unavailable");
        }
        var changes = result.Suggestions.Where(s => action switch
        {
            SelectionAction.Proofread => s.Category is "grammar" or "spelling" or "punctuation",
            SelectionAction.Shorten => s.Category == "clarity" && s.Replacements[0].Length < s.Original.Length,
            _ => s.Category is "grammar" or "spelling" or "punctuation" or "clarity" or "fluency" or "consistency" or "vocabulary",
        }).ToArray();
        string? updated = new DraftReview().Apply(passage, changes);
        if (updated == passage || string.IsNullOrWhiteSpace(updated))
            return new([new(1, passage, preferences.Locale, [], "no_improvement")]) { Model = "Local Rust engine" };

        var explanation = string.Join(" ", changes.Select(c => c.Explanation).Distinct().Take(3));
        string categories = string.Join(", ", changes.Select(c => c.Category).Distinct());
        return new([new(1, passage, preferences.Locale, [updated], Explanation: explanation)], updated)
            {
                Model = "Local Rust engine",
                LocalFixSummary = $"{changes.Length} {(changes.Length == 1 ? "fix" : "fixes")} · {categories}"
            };
    }
}
