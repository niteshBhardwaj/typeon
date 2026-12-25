using TypeOn.Preferences;

namespace WritingAssistant.Engine;

public enum SelectionAction { Improve, Rephrase, Translate, Proofread, Shorten, Tone, Custom, Ask }

public sealed record SelectionTab(SelectionAction Action, string Name, string? Prompt = null);

public static class SelectionTabs
{
    public const int VisibleCount = 3;
    public const int NameLimit = 24;

    public static bool StreamsPreview(SelectionAction action) => action is
        SelectionAction.Improve or SelectionAction.Rephrase or SelectionAction.Translate or
        SelectionAction.Custom or SelectionAction.Shorten or SelectionAction.Tone;

    public static IReadOnlyList<SelectionTab> Default { get; } = Array.AsReadOnly<SelectionTab>(
    [
        new(SelectionAction.Improve, "Improve"),
        new(SelectionAction.Rephrase, "Rephrase"),
        new(SelectionAction.Tone, "Tone"),
        new(SelectionAction.Translate, "Translate"),
        new(SelectionAction.Proofread, "Proofread"),
        new(SelectionAction.Shorten, "Shorten"),
    ]);

    public static string? ValidateCustom(string? name, string? prompt, IEnumerable<SelectionTab> otherTabs)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > NameLimit || name.Any(char.IsControl))
            return $"Enter a tab name up to {NameLimit} characters.";
        if (name.Equals("More", StringComparison.OrdinalIgnoreCase) ||
            otherTabs.Concat(Default).Any(tab => name.Equals(tab.Name, StringComparison.OrdinalIgnoreCase)))
            return "Choose a unique tab name.";
        if (!IsValidPrompt(prompt))
            return $"Enter a prompt up to {ParagraphRewrite.CustomLimit} characters.";
        return null;
    }

    internal static bool IsValidPrompt(string? prompt) =>
        !string.IsNullOrWhiteSpace(prompt) && prompt.Length <= ParagraphRewrite.CustomLimit &&
        !prompt.Any(character => char.IsControl(character) && character is not ('\t' or '\r' or '\n'));

    public static SelectionTab[] Load(string path)
    {
        var saved = PreferenceFiles.Read<SelectionTab[]>(path) ?? [];
        var tabs = new List<SelectionTab>();
        foreach (var tab in saved)
        {
            if (tab is null)
                continue;
            if (Default.FirstOrDefault(builtIn => builtIn.Action == tab.Action) is { } builtIn)
            {
                if (!tabs.Contains(builtIn))
                    tabs.Add(builtIn);
            }
            else if (tab.Action == SelectionAction.Custom &&
                ValidateCustom(tab.Name?.Trim(), tab.Prompt?.Trim(), tabs) is null)
                tabs.Add(tab with { Name = tab.Name!.Trim(), Prompt = tab.Prompt!.Trim() });
        }
        tabs.AddRange(Default.Where(tab => !tabs.Contains(tab)));
        return [.. tabs];
    }

    public static void Save(string path, SelectionTab[] tabs) => PreferenceFiles.Save(path, tabs);

    public static string PromptFor(SelectionAction action) => action switch
    {
        SelectionAction.Improve => SelectionWriting.Prompt(RewriteStyle.Improve, null),
        SelectionAction.Rephrase => SelectionWriting.Prompt(RewriteStyle.Rephrase, null),
        SelectionAction.Translate => SelectionWriting.Prompt(RewriteStyle.Improve, "the selected language"),
        SelectionAction.Proofread => ParagraphRewrite.Instruction(RewriteStyle.Proofread, null) + MultilingualWriting.RewriteOutput("its original language"),
        SelectionAction.Shorten => SelectionWriting.Prompt(RewriteStyle.Shorter, null),
        SelectionAction.Tone => string.Join(Environment.NewLine + Environment.NewLine,
            Enum.GetValues<TonePreset>().Select(tone => tone + Environment.NewLine +
                SelectionWriting.Prompt(RewriteStyle.Improve, null, tone))),
        _ => "",
    };
}
