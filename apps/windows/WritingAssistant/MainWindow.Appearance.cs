using System.Text.Json.Serialization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using TypeOn.Preferences;
using WritingAssistant.Engine;
using Windows.UI.ViewManagement;

namespace WritingAssistant;

[JsonConverter(typeof(JsonStringEnumConverter<AppearanceMode>))]
internal enum AppearanceMode { System, Light, Dark }

public sealed partial class MainWindow
{
    internal sealed record AppearancePreferences(AppearanceMode? Mode,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Dark = null);

    private readonly SolidColorBrush appearanceCanvas = new();
    private readonly UISettings systemAppearance = new();
    private PreferenceWriter<AppearancePreferences> appearanceWriter = null!;
    private AppearanceMode appearanceMode;
    private ElementTheme appearanceTheme = ElementTheme.Light;
    private bool DarkAppearance => appearanceTheme == ElementTheme.Dark;

    private void InitializeAppearance(StartupSetting<AppearancePreferences> setting)
    {
        if (setting.Value is { } saved)
        {
            appearanceMode = saved.Mode is { } mode && Enum.IsDefined(mode) ? mode : saved.Dark switch
            {
                true => AppearanceMode.Dark,
                false => AppearanceMode.Light,
                null => AppearanceMode.System,
            };
        }
        if (setting.Error is not null)
        {
            ShowAppearanceStatus("TypeOn couldn’t load your saved theme.");
        }
        appearanceWriter = new(new(appearanceMode), value => PreferenceFiles.Save(setting.Path, value),
            (previous, _) =>
            {
                SetAppearance(previous.Mode ?? AppearanceMode.System);
                ShowAppearanceStatus("TypeOn couldn’t save your theme.");
            });
        WorkspaceRoot.RequestedTheme = appearanceTheme = ResolveAppearance();
        appearanceCanvas.Color = InlineCardPalette.ToXamlColor(InlineCardPalette.For(DarkAppearance).Canvas);
        AppearanceTheme.SelectedIndex = (int)appearanceMode;
        AppearanceTheme.SelectionChanged += (_, _) =>
        {
            if (AppearanceTheme.SelectedIndex >= 0)
                SelectAppearance((AppearanceMode)AppearanceTheme.SelectedIndex);
        };
    }

    private ElementTheme ResolveAppearance()
    {
        if (appearanceMode == AppearanceMode.Light)
            return ElementTheme.Light;
        if (appearanceMode == AppearanceMode.Dark)
            return ElementTheme.Dark;
        // Windows uses a light foreground when the system app theme is dark.
        var foreground = systemAppearance.GetColorValue(UIColorType.Foreground);
        return 5 * foreground.G + 2 * foreground.R + foreground.B > 8 * 128 ? ElementTheme.Dark : ElementTheme.Light;
    }

    private void SelectAppearance(AppearanceMode mode)
    {
        if (mode == appearanceMode)
            return;
        SetAppearance(mode);
        appearanceWriter.Queue(new(mode));
    }

    private void SetAppearance(AppearanceMode mode)
    {
        appearanceMode = mode;
        AppearanceTheme.SelectedIndex = (int)mode;
        AppearanceStatus.Visibility = Visibility.Collapsed;
        launcherReview?.UpdateThemeHint(mode);
        ApplyAppearance();
    }

    private void ApplyAppearance()
    {
        appearanceTheme = ResolveAppearance();
        WorkspaceRoot.RequestedTheme = appearanceTheme;
        if (launcherWorkspaceRoot is { } host)
            host.RequestedTheme = appearanceTheme;
        RefreshAppearance();
        WorkspaceLayout.Reveal(WorkspaceRoot);
    }

    private void RefreshAppearance()
    {
        bool dark = DarkAppearance;
        appearanceCanvas.Color = InlineCardPalette.ToXamlColor(InlineCardPalette.For(dark).Canvas);
        foreach (var tool in detachedTools) ThemeDetachedTool(tool);
        chatWindow?.SetTheme(dark);
        floatingLauncher?.SetTheme(dark);
        selectionTools?.SetTheme(dark);
        writingDot?.SetTheme(dark);
        draftWindow?.SetTheme(dark);
        launcherReview?.SetTheme(dark);
        reviewDispatcher.SetTheme(dark);
        UpdateSampleFilterChips();
        UpdateSampleDecorationOverlay(sampleAnalysis);
    }

    private void ShowAppearanceStatus(string message)
    {
        AppearanceStatus.Text = message;
        AppearanceStatus.Visibility = Visibility.Visible;
    }
}
