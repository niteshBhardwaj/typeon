using System.Text.Json;
using TypeOn.Inference;

namespace WritingAssistant.Engine;

public enum DraftContext { General, Prompt, Document, Email, Message, Title, Video }
public enum DraftAction { Start, Ideas, Shorten, Alternative, Revise }
public sealed record DraftStarter(string Label, string Seed);

// The inline video example is the only starter that can generate immediately.
public static class DraftWriting
{
    private const string VideoReference = "[your reference or idea]";
    private const string ReferenceLead = "Write a video prompt inspired by";
    private const string ReferenceTail = ". Include camera movement, lighting and sound.";

    // Match only fields from the selected starter. Brackets in a free-form
    // brief (for example, a camera direction) can be intentional.
    public static bool NeedsStarterDetails(string? seed, string brief)
    {
        if (seed is null) return false;
        if (brief.Trim().Equals(seed.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
        var remaining = brief.AsSpan().TrimStart();
        int start = seed.IndexOf('[');
        if (start < 0) return false;
        var prefix = seed.AsSpan(0, start).Trim();
        bool matching = remaining.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        if (matching) remaining = remaining[prefix.Length..];
        bool empty = false;
        while (start >= 0)
        {
            int end = seed.IndexOf(']', start + 1);
            if (end < 0) break;
            if (brief.Contains(seed[start..(end + 1)], StringComparison.OrdinalIgnoreCase)) return true;
            start = seed.IndexOf('[', end + 1);
            if (!matching) continue;
            // Follow the fixed text between slots in order. Other slots may
            // already have been replaced, so the full seed is no longer a prefix.
            var literal = seed.AsSpan((end + 1)..(start < 0 ? seed.Length : start));
            remaining = remaining.TrimStart();
            if (remaining.IsEmpty) return true;
            var separator = literal.Trim();
            if (separator.IsEmpty)
            {
                if (start >= 0) matching = false;
                continue;
            }
            int index = FindSeparator(remaining, separator, literal);
            if (index < 0) matching = false;
            else
            {
                empty |= index == 0;
                remaining = remaining[(index + separator.Length)..];
            }
        }
        return matching && empty;
    }

    private static int FindSeparator(ReadOnlySpan<char> text, ReadOnlySpan<char> separator, ReadOnlySpan<char> literal)
    {
        // Skip embedded matches such as "before-and-after" for " before ".
        int offset = 0;
        while (offset < text.Length)
        {
            int found = text[offset..].IndexOf(separator, StringComparison.OrdinalIgnoreCase);
            if (found < 0) break;
            int index = offset + found;
            int end = index + separator.Length;
            if ((index == 0 || !char.IsWhiteSpace(literal[0]) || char.IsWhiteSpace(text[index - 1])) &&
                (end == text.Length || !char.IsWhiteSpace(literal[^1]) || char.IsWhiteSpace(text[end])))
                return index;
            offset = index + 1;
        }
        return -1;
    }

    public static bool MissingReference(string brief)
    {
        if (brief.Contains(VideoReference, StringComparison.OrdinalIgnoreCase)) return true;
        // Deleting the selected token can leave the original template empty.
        // Only examine the slot in that template, never arbitrary free-form briefs.
        var text = brief.AsSpan().TrimStart();
        if (!text.StartsWith(ReferenceLead, StringComparison.OrdinalIgnoreCase)) return false;
        var slot = text[ReferenceLead.Length..].TrimStart();
        return slot.StartsWith(ReferenceTail, StringComparison.OrdinalIgnoreCase);
    }
    public const string VideoExample = "At dawn, a red paper boat drifts down a rain-washed street. Track it at water level as reflections of city lights ripple across the pavement. Pull back slowly to reveal the morning skyline. Soft rain gives way to birdsong.";

    public static DraftStarter[] VideoStarters() => [
        new("Describe the video you want", "Invent an original short cinematic scene. Describe the subject, movement, setting, lighting, camera and sound. Return one vivid video prompt without headings or placeholders."),
        new("Give a reference or idea", $"{ReferenceLead} {VideoReference}{ReferenceTail}")];

    public static string Name(DraftContext context) => context switch
    {
        DraftContext.Prompt => "AI prompt",
        DraftContext.Video => "Video prompt",
        DraftContext.Document => "Document",
        DraftContext.Email => "Email",
        DraftContext.Message => "Message",
        DraftContext.Title => "Title or subject",
        _ => "General writing"
    };

    public static DraftStarter[] Starters(DraftContext context) => context switch
    {
        DraftContext.Video => VideoStarters(),
        DraftContext.Prompt => [
            new("Describe your design idea", "Write a design prompt for "),
            new("List features to include", "Create a build prompt with prioritized features and acceptance tests for "),
            new("Turn notes into a prompt", "Turn these notes into a clear prompt with a goal and constraints. ")],
        DraftContext.Document => [
            new("Outline a proposal", "Outline a proposal for "),
            new("Write an opening paragraph", "Write an opening paragraph about "),
            new("Create a meeting agenda", "Create a meeting agenda to discuss ")],
        DraftContext.Email => [
            new("Draft a follow-up", "Write a follow-up email about "),
            new("Ask for feedback", "Ask for feedback on "),
            new("Write a polite request", "Politely ask for ")],
        DraftContext.Message => [
            new("Share an update", "Share this progress update with my team. "),
            new("Ask for help", "Ask my teammate for help with "),
            new("Explain a blocker", "Briefly explain what is blocking ")],
        DraftContext.Title => [
            new("Suggest a title", "Write a title for "),
            new("Write a subject line", "Write an email subject for "),
            new("Make it specific", "Create a short, specific heading for ")],
        _ => [
            new("Help me start", "Help me start writing about "),
            new("Turn notes into a draft", "Turn these notes into a clear draft. "),
            new("Brainstorm ideas", "Suggest three ideas for ")]
    };

    public static string[] Options(DraftContext context) => context switch
    {
        DraftContext.Prompt => ["Visual design", "Behavior", "Acceptance tests"],
        DraftContext.Video => ["Camera movement", "Lighting and color", "Sound and atmosphere"],
        DraftContext.Document => ["Project team", "Leadership", "General audience"],
        DraftContext.Email or DraftContext.Message => ["Warm", "Direct", "Professional"],
        _ => ["Concise", "Conversational", "Formal"]
    };

    public static string Question(DraftContext context) => context switch
    {
        DraftContext.Prompt => "What should the prompt emphasize?",
        DraftContext.Video => "What should the scene emphasize?",
        DraftContext.Document => "Who will read this?",
        _ => "What style fits?"
    };

    private static string Prefix(DraftContext context, string? option, bool multiline, int limit)
    {
        string format = context switch
        {
            DraftContext.Video => "Write one ready-to-use video prompt. Preserve the requested subject and style. Describe visible action, framing, camera movement, lighting and sound where appropriate. No headings or placeholders.",
            DraftContext.Prompt => "Write a reusable AI prompt. Do not perform the task. Default to 60–100 words. For product design, specify the main screen and a testable outcome.",
            DraftContext.Email => "Write just the email body. Keep requests focused. Leave missing identifiers as placeholders.",
            DraftContext.Title => "Write one short title or subject line.",
            _ => $"Write for this format. {Name(context)}."
        };
        string style = option is null ? "" : $" {Question(context)} {option}.";
        string lines = multiline && context != DraftContext.Title ? "" : " One line only.";
        string unknowns = context == DraftContext.Video ? "" : " Use [placeholders] for essential unknowns.";
        return $"{format}{style}{lines} Max {limit} characters. Return only the text. Default to concise plain text.{unknowns}\n";
    }

    public static int BriefLimit(DraftContext context, string? option, bool multiline, int limit) =>
        InferenceRequest.MaxInstructionLength - Prefix(context, option, multiline, limit).Length;

    public static InferenceRequest? Request(DraftAction action, DraftContext context, string brief, string? option,
        string draft, string locale, ulong revision, bool multiline, int limit)
    {
        bool revise = action is DraftAction.Shorten or DraftAction.Alternative or DraftAction.Revise;
        if (context == DraftContext.Video && action == DraftAction.Start && MissingReference(brief)) return null;
        if (action is DraftAction.Start or DraftAction.Revise && string.IsNullOrWhiteSpace(brief) ||
            revise && string.IsNullOrWhiteSpace(draft)) return null;
        string direction = action switch
        {
            DraftAction.Shorten => "Shorten the passage while preserving facts, names and intent.",
            DraftAction.Alternative => "Give a different version of the passage without changing the facts or intent.",
            DraftAction.Revise => "Edit the supplied draft. Prioritize the requested length and format. Cut secondary details as needed, preserving core facts. " + brief.Trim(),
            _ => brief.Trim()
        };
        // Starter requests deliberately never include text from either editor.
        string instruction = action == DraftAction.Ideas
            ? "Suggest three distinct writing starters for " + Name(context) +
              ". " + (context switch
              {
                  DraftContext.Prompt => "Help write prompts for design, features and acceptance tests. ",
                  DraftContext.Video => "Help write video prompts about a subject, camera movement or lighting. ",
                  _ => ""
              }) +
              "Return only JSON in this exact format, with localized labels and editable prompt seeds. " +
              "{\"version\":1,\"ideas\":[{\"label\":\"up to 48 characters\",\"seed\":\"up to 240 characters\"}]}. " +
              "Use one short [placeholder] per seed. Use plain text without links, markup or newlines."
            : Prefix(context, option, multiline, limit) + direction;
        var request = new InferenceRequest(InferenceRequest.Version, Guid.NewGuid(), Guid.NewGuid(), revision,
            revise ? "rewrite" : "draft", locale, revise ? draft : "", instruction);
        return request.IsValid() ? request : null;
    }

    public static DraftStarter[] ParseIdeas(string text)
    {
        if (text.Length > 4096) return [];
        try
        {
            using var json = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 4 });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2 ||
                !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out int number) || number != 1 ||
                !root.TryGetProperty("ideas", out var ideas) || ideas.ValueKind != JsonValueKind.Array ||
                ideas.GetArrayLength() is < 1 or > 3) return [];
            var result = new List<DraftStarter>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var idea in ideas.EnumerateArray())
            {
                if (idea.ValueKind != JsonValueKind.Object || idea.EnumerateObject().Count() != 2 ||
                    Read(idea, "label", 48) is not { } label || Read(idea, "seed", 240) is not { } seed ||
                    !seen.Add(label) || !seen.Add(seed)) return [];
                result.Add(new(label, seed));
            }
            return [.. result];
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return []; }

        static string? Read(JsonElement idea, string name, int max)
        {
            if (!idea.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String ||
                property.GetString() is not { } value || value.Length > max || string.IsNullOrWhiteSpace(value) ||
                value.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) ||
                value.IndexOfAny(['<', '>', '\u0060', '/', '\\', ':', '\u2028', '\u2029']) >= 0 ||
                !PlainPlaceholders(value, name == "seed") ||
                value.Contains("www.", StringComparison.OrdinalIgnoreCase)) return null;
            return value.Trim();
        }
    }

    // Seeds are displayed in a plain TextBox. Allow short editable fields,
    // but reject bracketed links, markup and incomplete or nested fields.
    private static bool PlainPlaceholders(string text, bool seed)
    {
        int start = -1;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '[')
            {
                if (!seed || start >= 0 || (i > 0 && text[i - 1] == '!')) return false;
                start = i + 1;
            }
            else if (text[i] == ']')
            {
                if (start < 0 || i - start > 60 || text.AsSpan(start, i - start).Trim().IsEmpty ||
                    (i + 1 < text.Length && text[i + 1] is '(' or '[')) return false;
                start = -1;
            }
            else if (start >= 0 && !char.IsLetterOrDigit(text[i]) && text[i] is not (' ' or '-' or '\'' or '’') &&
                char.GetUnicodeCategory(text[i]) is not (System.Globalization.UnicodeCategory.NonSpacingMark or
                    System.Globalization.UnicodeCategory.SpacingCombiningMark)) return false;
        }
        return start < 0;
    }
}

public sealed class DraftVersions
{
    private readonly List<string> previous = [];
    public bool HasPrevious => previous.Count > 0;
    public void Remember(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || previous.LastOrDefault() == text) return;
        if (previous.Count == 2) previous.RemoveAt(0);
        previous.Add(text);
    }
    public string? Back()
    {
        if (previous.Count == 0) return null;
        string text = previous[^1];
        previous.RemoveAt(previous.Count - 1);
        return text;
    }
}
