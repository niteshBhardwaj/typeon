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

    private void OpenSnippetManager(object sender, RoutedEventArgs args) => OpenSnippets(null, false);

    private SnippetInsertion? CaptureSnippetInsertion()
    {
        if (reviewRequested || previousSnippetParagraph is not { } paragraph ||
            currentTarget is not { } target || target.Field != paragraph.Field || !CanInspectTarget(target))
            return null;
        // Keyboard navigation can invalidate the analysis revision while the draft is still unchanged.
        // Capture rechecks the active native field, text and selection before the picker opens.
        return SnippetInsertion.Capture(paragraph, unavailable: reason => trace?.Policy("SnippetCaptureUnavailable", reason));
    }

    private void TryOpenLiteralSnippets(FocusedParagraph paragraph, FocusedParagraph preceding)
    {
        if (snippetWindow is not null || reviewRequested ||
            currentTarget is not { } target || target.Field != paragraph.Field || !CanInspectTarget(target))
            return;
        SnippetInsertion? captured = null;
        focusMonitor.UseCurrentRevision(paragraph.Revision, () => captured = SnippetInsertion.Capture(paragraph, preceding,
            reason => trace?.Policy("SnippetLiteralUnavailable", reason)));
        if (captured is not null)
        {
            trace?.Review("SnippetLiteralTrigger", paragraph);
            OpenSnippets(captured, false, literal: true);
        }
    }

    private void OpenSnippets(SnippetInsertion? insertion, bool create, bool literal = false)
    {
        if (snippetWindow is { } current)
        {
            current.Activate();
            SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(current));
            return;
        }
        int generation = accountGeneration;
        string? executable = insertion is null ? null : currentTarget?.Executable;
        var preferences = writingSnapshot.Preferences;
        string language = preferences.LanguageMode is "auto" or "en" ? preferences.Locale : preferences.LanguageMode;
        var window = new SnippetWindow(snippetLibrary, profiles?.Active, ReadKey,
            CultureInfo.GetCultureInfo(language), insertion,
            () => CanInspectApps && generation == accountGeneration &&
                (executable is null || ManagedAppAllowed(executable)),
            kind =>
            {
                if (insertion is null)
                    trace?.Policy(kind);
                else
                    trace?.Review(kind, insertion.Snapshot);
            }, create);
        snippetWindow = window;
        window.Closed += (_, _) => snippetWindow = null;
        if (literal)
        {
            if (window.AppWindow.Presenter is OverlappedPresenter presenter)
                presenter.IsAlwaysOnTop = true;
            window.AppWindow.Show(activateWindow: false);
        }
        else
        {
            window.Activate();
            SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(window));
        }
        trace?.Policy(create ? "SnippetCreationOpened" : "SnippetPickerOpened");
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SetForegroundWindow(nint window);
}
