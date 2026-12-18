using TypeOn.Preferences;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    internal sealed record StartupSetting<T>(string Path, T? Value, string? Error = null) where T : class;

    // Only data crosses the worker boundary. Read each setting independently so
    // a damaged file cannot reset the rest of the profile or enable checking.
    internal sealed class StartupProfile
    {
        internal string Directory { get; }
        internal bool ReviewForQa { get; }
        internal AppExclusions ExclusionStore { get; }
        internal bool ExclusionsLoaded { get; }
        internal string[] Exclusions { get; }
        internal StartupSetting<FirstUseState> Welcome { get; }
        internal StartupSetting<AppearancePreferences> Appearance { get; }
        internal StartupSetting<SelectionTab[]> Tabs { get; }
        internal StartupSetting<WritingModelDefaults> Models { get; }
        internal ShortcutPreferences Shortcuts { get; }
        internal bool ShortcutsLoaded { get; }
        internal StartupSetting<InlineJumpOption> Jump { get; }
        internal StartupSetting<WritingDotOptions> Dot { get; }
        internal StartupSetting<DraftOptionsState> Review { get; }
        internal StartupSetting<FloatingLauncher.Settings> Launcher { get; }
        internal PreferenceProfiles? Profiles { get; }

        internal StartupProfile(string directory, string[] arguments)
        {
            Directory = directory;
            ReviewForQa = arguments.Contains("--qa-review-window", StringComparer.Ordinal);
            const string prefix = "--exclusions-file=";
            string? argument = arguments.FirstOrDefault(arg => arg.StartsWith(prefix, StringComparison.Ordinal));
            ExclusionStore = new(argument is null ? Path.Combine(Program.Storage, "app-exclusions.json") : argument[prefix.Length..]);
            ExclusionsLoaded = ExclusionStore.TryLoad(out var exclusions);
            Exclusions = exclusions;

            // Identify existing profiles before anything creates new files.
            Welcome = Read<FirstUseState>("first-use.json", path =>
            {
                if (PreferenceFiles.Read<FirstUseState>(path) is { } saved) return saved;
                bool established = System.IO.Directory.Exists(directory) &&
                    System.IO.Directory.EnumerateFileSystemEntries(directory).Any();
                var state = new FirstUseState(established);
                PreferenceFiles.Save(path, state);
                return state;
            });
            Appearance = Read<AppearancePreferences>("appearance.json");
            Tabs = Read<SelectionTab[]>("selection-tabs.json", SelectionTabs.Load);
            Models = Read<WritingModelDefaults>("writing-models.json");
            Shortcuts = new(Path.Combine(directory, ReviewForQa ? "qa-keyboard-shortcuts.json" : "keyboard-shortcuts.json"), ReviewForQa);
            try
            {
                Shortcuts.Load();
                ShortcutsLoaded = true;
            }
            catch (Exception error) when (IsPreferenceError(error)) { ShortcutsLoaded = false; }
            Jump = Read<InlineJumpOption>(ReviewForQa ? "qa-inline-jump.json" : "inline-jump.json");
            Dot = Read<WritingDotOptions>("writing-dot.json");
            Review = Read<DraftOptionsState>("draft-review.json");
            Launcher = Read<FloatingLauncher.Settings>("floating-launcher.json");
            try { Profiles = new PreferenceProfiles(directory); }
            catch (Exception error) when (IsPreferenceError(error)) { Profiles = null; }
        }

        private StartupSetting<T> Read<T>(string name, Func<string, T?>? load = null) where T : class
        {
            string path = Path.Combine(Directory, name);
            try { return new(path, load is null ? PreferenceFiles.Read<T>(path) : load(path)); }
            catch (Exception error) when (IsPreferenceError(error))
            {
                return new(path, null, error.GetType().Name);
            }
        }
    }
}
