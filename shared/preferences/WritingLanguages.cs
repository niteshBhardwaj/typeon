namespace TypeOn.Inference;

public static class WritingLanguages
{
    public const int SelectionLimit = 24000;

    public static IReadOnlyList<(string Tag, string Label)> Translation { get; } = Array.AsReadOnly(new[]
    {
        ("zh-Hans", "Chinese (Simplified)"), ("nl", "Dutch"), ("en-GB", "English (United Kingdom)"),
        ("en-US", "English (United States)"), ("fr", "French"), ("de", "German"), ("id", "Indonesian"),
        ("it", "Italian"), ("ja", "Japanese"), ("ko", "Korean"), ("es", "Spanish"),
        ("es-AR", "Spanish (Argentina)"), ("es-MX", "Spanish (Mexico)"), ("pl", "Polish"),
        ("pt-PT", "Portuguese (Portugal)"), ("pt-BR", "Portuguese (Brazil)"), ("sv", "Swedish"),
        ("tr", "Turkish"), ("uk", "Ukrainian"),
    });

    public static bool CanTranslate(string? tag) => Translation.Any(language => language.Tag == tag);
    public static bool CanRewrite(string tag) => Base(tag) is "en" or "es" or "de" or "uk" or "fr" or "it" or "pt";
    public static IReadOnlyList<(string Tag, string Label)> RewriteSources { get; } = Array.AsReadOnly(
        Translation.Concat(PreferenceDialects()).ToArray());
    public static bool CanChooseSource(string? tag, bool translating) =>
        (translating ? Translation : RewriteSources).Any(language => language.Tag == tag);
    public static string Base(string tag) => tag == "zh-Hans" ? tag : tag.Split('-', 2)[0];
    public static string Label(string tag) => RewriteSources.FirstOrDefault(language => language.Tag == tag).Label ?? tag;

    public static string? Resolve(string? detected, string preferred, bool translating = false) =>
        detected is null or "und" or "mixed" ? null :
        CanChooseSource(preferred, translating) && Base(preferred) == detected ? preferred :
        detected switch
        {
            "en" => "en-US",
            "pt" => "pt-PT",
            _ => CanTranslate(detected) ? detected : null,
        };

    private static IEnumerable<(string Tag, string Label)> PreferenceDialects() =>
        TypeOn.Preferences.PreferenceState.Dialects.Where(dialect => !CanTranslate(dialect.Locale));
}
