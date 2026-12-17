using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Windowing;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private readonly SnippetLibrary snippetLibrary;
    private SnippetWindow? snippetWindow;
    private FocusedParagraph? previousSnippetParagraph;
    private int snippetRequest;
    private int insertionPolicy;

    private void OpenSnippetManager(object sender, RoutedEventArgs args) => OpenSnippets(null, false);

    private Func<bool> CaptureInsertionPermission(FocusedTarget target)
    {
        var lifetime = contentRevoked.Token;
        int policy = insertionPolicy, generation = accountGeneration;
        return () => !lifetime.IsCancellationRequested && policy == Volatile.Read(ref insertionPolicy) &&
            generation == Volatile.Read(ref accountGeneration) && ManagedTargetAllowed(target);
    }

    private async Task OpenSnippetsAtFocusAsync(FocusedParagraph? paragraph, FocusedParagraph? preceding = null)
    {
        bool literal = preceding is not null;
        if (snippetWindow is not null || reviewRequested || paragraph is null ||
            currentTarget is not { } target || target.Field != paragraph.Field || !CanInspectTarget(target))
        {
            if (!literal) OpenSnippets(null, false);
            return;
        }
        int request = ++snippetRequest;
        var permitted = CaptureInsertionPermission(target);
        if (literal && !focusMonitor.IsCurrent(paragraph.Revision)) return;
        var captured = await SnippetInsertion.CaptureAsync(paragraph, permitted, preceding,
            reason => trace?.Policy(literal ? "SnippetLiteralUnavailable" : "SnippetCaptureUnavailable", reason));
        if (request != snippetRequest || quitting || reviewRequested || !permitted() ||
            currentTarget?.Field != paragraph.Field || !CanInspectTarget(target) || !NativeEditHost.IsActive(paragraph))
            return;
        if (literal)
        {
            if (captured is null || !focusMonitor.IsCurrent(paragraph.Revision)) return;
            trace?.Review("SnippetLiteralTrigger", paragraph);
        }
        OpenSnippets(captured, false, literal);
    }

    private void OpenSnippets(SnippetInsertion? insertion, bool create, bool literal = false)
    {
        snippetRequest++;
        if (snippetWindow is { } current)
        {
            PresentTool(current);
            return;
        }
        int generation = accountGeneration;
        string? executable = insertion is null ? null : currentTarget?.Executable;
        var preferences = writingSnapshot.Preferences;
        string language = preferences.LanguageMode is "auto" or "en" ? preferences.Locale : preferences.LanguageMode;
        var window = new SnippetWindow(snippetLibrary, profiles?.Active, ReadKey,
            CultureInfo.GetCultureInfo(language), insertion,
            () => CanInspectApps && generation == accountGeneration &&
                (executable is null || ManagedAppAllowed(executable) && !LocallyExcluded(executable)),
            kind =>
            {
                if (insertion is null)
                    trace?.Policy(kind);
                else
                    trace?.Review(kind, insertion.Snapshot);
            }, create);
        snippetWindow = window;
        window.Closed += (_, _) => snippetWindow = null;
        if (literal && launcherReview is not { HasLauncherPopup: true })
        {
            if (window.AppWindow.Presenter is OverlappedPresenter presenter)
                presenter.IsAlwaysOnTop = true;
            window.AppWindow.Show(activateWindow: false);
        }
        else
        {
            PresentTool(window);
        }
        trace?.Policy(create ? "SnippetCreationOpened" : "SnippetPickerOpened");
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SetForegroundWindow(nint window);
}
