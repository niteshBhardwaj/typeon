namespace TypeOn.Inference;

public static class WritingLanguages
{
    public const int SelectionLimit = 24000;

    public static IReadOnlyList<(string Tag, string Label)> Translation { get; } = Array.AsReadOnly(new[]
    {
        ("ar", "Arabic"),
        ("bn", "Bengali"),
        ("bg", "Bulgarian"),
        ("zh-Hans", "Chinese (Simplified)"),
        ("zh-Hant", "Chinese (Traditional)"),
        ("hr", "Croatian"),
        ("cs", "Czech"),
        ("da", "Danish"),
        ("nl", "Dutch"),
        ("en-GB", "English (United Kingdom)"),
        ("en-US", "English (United States)"),
        ("fi", "Finnish"),
        ("fr", "French"),
        ("de", "German"),
        ("el", "Greek"),
        ("gu", "Gujarati"),
        ("he", "Hebrew"),
        ("hi", "Hindi"),
        ("hu", "Hungarian"),
        ("id", "Indonesian"),
        ("it", "Italian"),
        ("ja", "Japanese"),
        ("kn", "Kannada"),
        ("ko", "Korean"),
        ("ms", "Malay"),
        ("ml", "Malayalam"),
        ("mr", "Marathi"),
        ("ne", "Nepali"),
        ("nb", "Norwegian Bokmål"),
        ("fa", "Persian"),
        ("pl", "Polish"),
        ("pt-BR", "Portuguese (Brazil)"),
        ("pt-PT", "Portuguese (Portugal)"),
        ("pa", "Punjabi"),
        ("ro", "Romanian"),
        ("ru", "Russian"),
        ("sk", "Slovak"),
        ("es", "Spanish"),
        ("es-AR", "Spanish (Argentina)"),
        ("es-MX", "Spanish (Mexico)"),
        ("sw", "Swahili"),
        ("sv", "Swedish"),
        ("tl", "Tagalog"),
        ("ta", "Tamil"),
        ("te", "Telugu"),
        ("th", "Thai"),
        ("tr", "Turkish"),
        ("uk", "Ukrainian"),
        ("ur", "Urdu"),
        ("vi", "Vietnamese"),
    });

    public static bool CanTranslate(string? tag) => Translation.Any(language => language.Tag == tag);
    public static bool CanRewrite(string tag) => Base(tag) is "en" or "es" or "de" or "uk" or "fr" or "it" or "pt";
    private static IReadOnlyList<(string Tag, string Label)> KnownSources { get; } = Array.AsReadOnly(
        Translation.Concat(PreferenceDialects()).ToArray());
    public static IReadOnlyList<(string Tag, string Label)> RewriteSources { get; } = Array.AsReadOnly(
        KnownSources.Where(entry => CanRewrite(entry.Tag)).ToArray());
    public static bool CanChooseSource(string? tag, bool translating) =>
        (translating ? Translation : KnownSources).Any(language => language.Tag == tag);
    public static string Base(string tag) => tag is "zh-Hans" or "zh-Hant" ? tag : tag.Split('-', 2)[0];
    public static string Label(string tag) => KnownSources.FirstOrDefault(language => language.Tag == tag).Label ?? tag;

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
