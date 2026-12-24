using Microsoft.UI.Xaml;
using TypeOn.Inference;
using TypeOn.Preferences;
using WritingAssistant.Badge;
using WritingAssistant.Engine;
using WritingAssistant.Focus;
using Rectangle = System.Drawing.Rectangle;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    internal sealed record WritingDotOptions(bool Show, string[]? HiddenApps = null, string[]? CopyOnlyApps = null);
    private string[] dotExclusions = [];
    private string[] copyOnlyApps = [];
    private bool writingOptionsUnreadable;
    private PreferenceWriter<WritingDotOptions> dotWriter = null!;
    private WritingDot? writingDot;
    private DraftInsertion? dotTarget;
    private int dotRequest;
    private bool updatingDot;
    private bool openingMarker;

    private void SetWritingApps(WritingDotOptions options)
    {
        dotExclusions = AppExclusions.Normalize((options.HiddenApps ?? []).OfType<string>());
        copyOnlyApps = AppExclusions.Normalize((options.CopyOnlyApps ?? []).OfType<string>());
        WritingDotApps.Text = string.Join(", ", dotExclusions);
        WritingCopyOnlyApps.Text = string.Join(", ", copyOnlyApps);
        if (draftTarget is { } target && CopyOnlyIn(target))
            draftWindow?.Detach("This app is set to Copy only.");
    }

    private void InitializeWritingDot(StartupSetting<WritingDotOptions> setting)
    {
        var current = setting.Value ?? new WritingDotOptions(setting.Error is null);
        writingOptionsUnreadable = setting.Error is not null;
        SetWritingApps(current);
        dotWriter = new(current, value => PreferenceFiles.Save(setting.Path, value), (previous, _) =>
        {
            updatingDot = true;
            writingOptionsUnreadable = setting.Error is not null && ReferenceEquals(previous, current);
            SetWritingApps(previous);
            WritingDotToggle.IsOn = previous.Show;
            updatingDot = false;
            HideWritingDot();
            focusMonitor.Invalidate();
            ShowAppearanceStatus("TypeOn couldn’t save the writing dot preference.");
        });
        WritingDot.Decorate(DeskWritingDot);
        WritingDotToggle.IsOn = current.Show;
        WritingDotToggle.Toggled += (_, _) =>
        {
            if (!updatingDot && !writingOptionsUnreadable)
                dotWriter.Queue(new(WritingDotToggle.IsOn, dotExclusions, copyOnlyApps));
            HideWritingDot();
            RefreshDeskDot();
            if (WritingDotToggle.IsOn) focusMonitor.Invalidate();
        };
        if (writingOptionsUnreadable)
            ShowAppearanceStatus("Writing preferences couldn’t be read. Save the app lists to restore insertion.");
    }

    private void SaveWritingDotApps(object sender, RoutedEventArgs args)
    {
        SetWritingApps(new(WritingDotToggle.IsOn, WritingDotApps.Text.Split(','), WritingCopyOnlyApps.Text.Split(',')));
        writingOptionsUnreadable = false;
        dotWriter.Queue(new(WritingDotToggle.IsOn, dotExclusions, copyOnlyApps));
        HideWritingDot();
        focusMonitor.Invalidate();
        ShowAppearanceStatus("Writing dot preferences updated.");
    }

    private bool ShowDotIn(FocusedTarget target) => WritingDotToggle.IsOn &&
        !AppExclusions.ContainsExecutable(dotExclusions, target.Executable);

    private bool CopyOnlyIn(FocusedTarget target) => writingOptionsUnreadable ||
        AppExclusions.ContainsExecutable(copyOnlyApps, target.Executable);

    private void HideWritingDot(long notified = 0)
    {
        var measured = notified != 0 && writingDot is { Visible: true } ? dotTarget?.Snapshot : null;
        dotRequest++;
        dotTarget?.Revoke();
        dotTarget = null;
        if (measured is not null)
            trace?.Review("WritingDotInvalidated", measured, notified);
        writingDot?.HideAfterPress(measured is null ? null : () => trace?.Review("WritingDotHidden", measured));
    }

    private async void ScheduleWritingDot(FocusObservation observation)
    {
        HideWritingDot();
        if (!WritingDotToggle.IsOn || draftWindow is not null || openingMarker || quitting ||
            observation.Paragraph is not { } snapshot || !DraftInsertion.IsCandidate(snapshot) ||
            currentTarget is not { } target || target.Field != snapshot.Field ||
            !CanImprove(target) || !ShowDotIn(target)) return;

        int request = dotRequest;
        bool Current() => !quitting && request == dotRequest && draftWindow is null &&
            focusMonitor.IsCurrent(snapshot.Revision) && CanImprove(target) && NativeEditHost.IsActive(snapshot);
        // Notepad also verifies the full document and active tab off-thread.
        // Start that longer check earlier, without relaxing any eligibility gate.
        await Task.Delay(snapshot.NotepadCaret is not null ? 80 : 180);
        if (!Current()) return;
        var capability = await DraftInsertion.CaptureAsync(snapshot, CaptureInsertionPermission(target));
        // A generic single-line EDIT may be a search, code or payment field.
        // Keep explicit shortcut access, but don't advertise it automatically.
        if (capability is not { Multiline: true } || !Current())
        {
            trace?.Review("WritingDotCaptureUnavailable", snapshot);
            return;
        }
        dotTarget = capability;
        PositionWritingDot();
    }

    private void PositionWritingDot()
    {
        if (dotTarget is not { } destination) return;
        var snapshot = destination.Snapshot;
        if (currentTarget is not { } target || target.Field != snapshot.Field || !CanImprove(target) ||
            !focusMonitor.IsCurrent(snapshot.Revision) || !NativeEditHost.IsActive(snapshot) ||
            !ShowDotIn(target) || draftWindow is not null || reviewRequested)
        {
            writingDot?.Hide();
            return;
        }
        var bounds = WritingDot.Placement(target.Bounds, snapshot.Field.Window.Handle,
            destination.RightToLeft, snapshot.IsFlowComposer, target.Caret);
        if (bounds.IsEmpty) { writingDot?.Hide(); return; }
        if (writingDot is null)
        {
            writingDot = new(PrepareOnPencilHover, trace);
            UpdateShortcutHints();
        }
        writingDot.ShowAt(bounds, DarkAppearance, () =>
        {
            if (ShowDotIn(target) && draftWindow is null && !openingMarker)
                _ = OpenFromMarkerAsync(snapshot, target, bounds);
        });
        trace?.Review("WritingDotShown", snapshot);
    }

    private async Task OpenFromMarkerAsync(FocusedParagraph snapshot, FocusedTarget target, Rectangle bounds)
    {
        openingMarker = true;
        trace?.Review("WritingDotClicked", snapshot);
        try
        {
            await OpenDraftAsync(snapshot, target, markerBounds: bounds);
        }
        finally
        {
            openingMarker = false;
            // A transient provider failure should not silence the field. Never
            // retry an edit or transfer the click to a newly focused editor.
            if (!quitting && draftWindow is null) focusMonitor.Invalidate();
        }
    }

    private void PrepareOnPencilHover()
    {
        // Prepare only the empty shell. Activation, binding and watching the
        // editor require an explicit click and a fresh capture.
        if (!quitting && draftWindow is null && floatingWriter is null && dotTarget is { } destination)
        {
            PrepareFloatingWriter(destination.Snapshot);
            floatingWriter?.PrepareInlineLayout(DarkAppearance);
        }
    }

    private void PrepareFloatingWriter(FocusedParagraph snapshot)
    {
        if (floatingWriter is not null) return;
        trace?.Review("DraftPreparing", snapshot);
        floatingWriter = CreateWriter();
        trace?.Review("DraftPrepared", snapshot);
    }

    private void RefreshDeskDot(string? text = null)
    {
        bool visible = WritingDotToggle.IsOn && CanReviewInference && (text ?? Sample.Text).Length == 0 &&
            !draftCommandRunning && draftWindow is null;
        DeskWritingDot.Visibility = FloatingSurface.Display(visible);
    }

    private void OpenDeskWriter(object sender, RoutedEventArgs args) => OpenDeskWriter();

    private void OpenStandaloneWriter(object sender, RoutedEventArgs args)
    {
        if (!CanReviewInference)
        {
            GuidedWritingStatus.Text = "Writing assistance is unavailable while checking is paused or restricted.";
            return;
        }
        int generation = accountGeneration;
        ShowWriter(new("another app", DraftContext.General, WritingLocale(), 0,
            () => !quitting && generation == accountGeneration && CanReviewInference,
            kind => trace?.Policy(kind)), null, Rectangle.Empty, true);
    }

    private void OpenDeskWriter()
    {
        if (Sample.Text.Length != 0 || !CanReviewInference || draftCommandRunning || !Sample.IsLoaded) return;
        ulong version = revision;
        int generation = accountGeneration;
        var saved = savedDraft;
        var originalSurface = WritingSurfaceHandle;
        bool Permitted() => !quitting && generation == accountGeneration && CanReviewInference;
        bool Current() => Permitted() && version == revision && saved == savedDraft && !draftCommandRunning &&
            Sample.IsLoaded && Sample.Text.Length == 0 && WritingSurfaceHandle == originalSurface;
        async Task<EditOutcome> Apply(string text)
        {
            if (!Current() || !SetForegroundWindow(originalSurface)) return EditOutcome.Stale;
            if (!Current() || !NativeEditHost.IsReviewForeground(originalSurface)) return EditOutcome.Stale;
            Sample.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
            if (!Current()) return EditOutcome.Stale;
            Sample.Select(0, 0);
            Sample.SelectedText = text;
            await ObserveDraftChange();
            return Sample.Text.ReplaceLineEndings() == text.ReplaceLineEndings() ? EditOutcome.Applied : EditOutcome.Unconfirmed;
        }

        var display = System.Windows.Forms.Screen.FromHandle(originalSurface).WorkingArea;
        var anchor = new Rectangle(display.Left + display.Width / 2 - 205, display.Top + display.Height / 2, 1, 1);
        if (DeskWritingDot.IsLoaded && DeskWritingDot.XamlRoot is { } root)
        {
            var point = DeskWritingDot.TransformToVisual(root.Content).TransformPoint(default);
            double scale = root.RasterizationScale;
            var pixels = new System.Drawing.Point((int)Math.Round(point.X * scale), (int)Math.Round(point.Y * scale));
            if (ClientToScreen(originalSurface, ref pixels))
                anchor = new Rectangle(pixels, new((int)(32 * scale), (int)(32 * scale)));
        }
        ShowWriter(new("writing desk", DraftContext.Document, WritingLocale(), version, Permitted,
            kind => trace?.Policy(kind), Desk: Apply), null, anchor, false);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ClientToScreen(nint window, ref System.Drawing.Point point);

    private string WritingLocale()
    {
        var prefs = writingSnapshot.Preferences;
        return prefs.LanguageMode is "auto" or "en" ? prefs.Locale : prefs.LanguageMode;
    }

    private async Task OpenDraftAsync(FocusedParagraph snapshot, FocusedTarget target, LauncherPopup? popup = null,
        Rectangle? markerBounds = null)
    {
        bool requireBlank = markerBounds.HasValue;
        if (snapshot.Field != target.Field || !CanImprove(target) ||
            snapshot.Text.Length != 0 && !DraftInsertion.IsCandidate(snapshot)) return;
        int request = Interlocked.Increment(ref rewriteCapture);
        int generation = accountGeneration;
        var allowed = CaptureInsertionPermission(target);
        bool Permitted() => !quitting && generation == accountGeneration && CanImprove(target);
        if (requireBlank)
        {
            // UI Automation Invoke can briefly activate the island even though
            // physical clicks never do. Let that invocation finish before
            // checking the editor. Never take focus back from an unrelated app.
            if (writingDot is not { IsDisposed: false } pressedMarker || !await pressedMarker.WaitForReleaseAsync())
                return;
            await Task.Delay(40);
            if (request != rewriteCapture || !allowed() || !Permitted() || !ShowDotIn(target) ||
                writingDot is not { IsDisposed: false } marker) return;
            if (NativeEditHost.IsReviewForeground(marker.Handle) &&
                !NativeEditHost.TryRestore(snapshot, marker.Handle)) return;
            if (!await Task.Run(() => NativeEditHost.WaitForEditorFocus(snapshot)) ||
                request != rewriteCapture || !allowed() || !Permitted()) return;
        }
        var capture = DraftInsertion.CaptureAsync(snapshot, allowed);
        if (requireBlank && !capture.IsCompleted) PrepareFloatingWriter(snapshot);
        var capability = await capture;
        trace?.Review(capability is null ? "DraftCaptureUnavailable" : "DraftCaptureReady", snapshot);
        if (requireBlank && capability is null || request != rewriteCapture || !allowed() || !Permitted() ||
            (popup is not null && popup != activeLauncherPopup) || !NativeEditHost.IsActive(snapshot)) return;

        // Pointer-down can hide the dot before verification completes.
        // Retain its click location for placement only, never as edit authority.
        var anchor = markerBounds ?? (writingDot is { Visible: true } dot && dotTarget?.Snapshot.Field == snapshot.Field
            ? dot.Bounds
            : new Rectangle(FloatingPlacement.WritingStart(target.Bounds, capability?.RightToLeft == true), new(1, 1)));
        if (CopyOnlyIn(target))
        {
            capability?.Revoke();
            capability = null;
        }
        var context = snapshot.IsVideoComposer ? DraftContext.Video : snapshot.IsGmailComposer ? DraftContext.Email :
            snapshot.IsChromeComposer ? DraftContext.General :
            snapshot.UsesComposerPaste ? DraftContext.Prompt :
            snapshot.NotepadCaret is not null ? DraftContext.Document :
            snapshot.OutlookSurface is not null ? DraftContext.Email : DraftContext.General;
        string name = snapshot.IsGmailComposer ? "Gmail" : snapshot.IsChromeComposer ? (target.Executable.StartsWith("msedge", StringComparison.OrdinalIgnoreCase) ? "Edge" : "Chrome") :
            snapshot.UsesComposerPaste ? "T3 Code" : snapshot.NotepadCaret is not null ? "Notepad" : "editor";
        ShowWriter(new(name, context,
            WritingLocale(), (ulong)snapshot.Revision, Permitted, kind => trace?.Review(kind, snapshot), capability,
            FromExternalMarker: requireBlank),
            target, anchor, popup is not null);
    }

    private DraftWindow? floatingWriter;
    private DraftWindow? hostedWriter;

    private void WriterEnded(DraftWindow window)
    {
        if (!ReferenceEquals(draftWindow, window)) return;
        bool standalone = draftTarget is null;
        draftWindow = null;
        draftTarget = null;
        if (window.LauncherHost != 0) FinishHostedTool(window, standalone);
        if (!quitting)
        {
            RefreshDeskDot();
            if (!standalone) focusMonitor.Invalidate();
        }
    }

    private PausedWriting? pausedWriting;
    private string? pausedPlan;

    private bool PauseForConnections(PausedWriting? saved)
    {
        if (quitting || SessionSuspended || saved is not null && pausedWriting is not null) return false;
        if (saved is not null)
        {
            pausedWriting = saved;
            pausedPlan = ChatGptForCorrection;
            PausedWriterBar.Visibility = Visibility.Visible;
        }
        draftWindow?.EndSession();
        OpenLauncherHome(LauncherDestination.Connections);
        return true;
    }

    private void ClearPausedWriter()
    {
        pausedWriting = null;
        pausedPlan = null;
        PausedWriterBar.Visibility = Visibility.Collapsed;
        PausedWriterStatus.Text = "";
    }

    private void CopyPausedWriter(object sender, RoutedEventArgs args)
    {
        if (pausedWriting is not { } saved || SessionSuspended || !CanReviewInference ||
            pausedPlan is not null && pausedPlan != ChatGptForCorrection) return;
        var content = string.Join(Environment.NewLine + Environment.NewLine,
            new[] { saved.Prompt, saved.Preview, saved.Changes }.Where(value => value.Length != 0));
        PausedWriterStatus.Text = WritingClipboard.TryCopy(content, privateContent: true)
            ? "Work copied to the clipboard." : "Could not copy. Your work is still here.";
    }

    private void DiscardPausedWriter(object sender, RoutedEventArgs args) => ClearPausedWriter();

    private void ResumeWriter(object sender, RoutedEventArgs args)
    {
        if (pausedWriting is not { } saved || !CanReviewInference || draftWindow is not null || quitting) return;
        if (pausedPlan is not null && pausedPlan != ChatGptForCorrection)
        {
            ClearPausedWriter();
            return;
        }
        int generation = accountGeneration;
        ShowWriter(new("another app", saved.Context, WritingLocale(), 0,
            () => !quitting && generation == accountGeneration && CanReviewInference,
            kind => trace?.Policy(kind)), null, Rectangle.Empty, true);
        if (draftWindow is not { } restored) return;
        restored.Restore(saved);
        ClearPausedWriter();
    }

    private DraftWindow CreateWriter(bool inline = true)
    {
        var window = new DraftWindow(PauseForConnections, WriterEnded, inline);
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(floatingWriter, window)) floatingWriter = null;
            if (ReferenceEquals(hostedWriter, window)) hostedWriter = null;
        };
        return window;
    }

    private void ShowWriter(DraftDestination destination, FocusedTarget? target, Rectangle anchor, bool hosted)
    {
        HideWritingDot();
        rewriteWindow?.Close();
        draftWindow?.EndSession();
        // Navigation tears down any previously hosted writer. Complete that
        // step before assigning the reusable view to the new session.
        if (hosted && launcherReview is { HasLauncherPopup: true } popup &&
            popup.Destination != LauncherDestination.WritingTools)
            popup.SelectLauncherPage(LauncherDestination.WritingTools, focus: false);
        if (trace is not null) destination.Trace("DraftOpening");
        var window = hosted ? hostedWriter ??= CreateWriter(false) : floatingWriter ??= CreateWriter();
        window.BeginSession(destination, DraftProviders());
        draftTarget = target;
        draftWindow = window;
        RefreshDeskDot();
        if (hosted) PresentTool(window);
        else
        {
            window.ShowNear(anchor, DarkAppearance, target?.Bounds);
            SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(window));
            if (target is { } editor)
                window.FinishEditorActivation(destination, editor.Field.Window.Handle, SetForegroundWindow);
        }
        destination.Trace("DraftOpened");
        if (trace is not null) window.TraceFirstFrame();
    }

    private List<DraftProvider> DraftProviders()
    {
        var providers = new List<DraftProvider>();
        var policy = GetInferencePolicy();
        int generation = accountGeneration;
        bool Current() => policy.IsCurrent() && generation == Volatile.Read(ref accountGeneration) &&
            AllowsFeature(ManagedFeature.Ai | ManagedFeature.Rewrite);
        if (profiles?.Active is { } account)
        {
            providers.Add(new("TypeOn writing service", async (input, token) =>
            {
                if (!Current() || profiles?.Active != account) return new(null, "policy_changed");
                if (ContentRedaction.Apply(input.Passage, policy.Redact).Ranges.Length != 0 ||
                    ContentRedaction.Apply(input.Instruction, policy.Redact).Ranges.Length != 0)
                    return new(null, "sensitive_passage");
                string key = await Task.Run(() => ReadKey(account), token);
                if (!Current() || profiles?.Active != account) return new(null, "policy_changed");
                return await inference.Preview(account, key, input, token);
            }));
        }
        if (ChatGptForCorrection is { } primary)
        {
            foreach (var choice in AiChoices())
            {
                var send = ChatGptSender(choice.Id, choice: choice);
                providers.Add(new(choice.Label, (input, token) => Current() && CanUseChoice(choice)
                    ? send(input, token) : Task.FromResult(new InferenceAttempt(null, "policy_changed")), primary,
                    (input, token, progress) => Current() && CanUseChoice(choice)
                        ? ChatGptSender(choice.Id, onDelta: progress, choice: choice)(input, token)
                        : Task.FromResult(new InferenceAttempt(null, "policy_changed"))));
            }
            if (providers.Count > 1 && providers[0].PlanAccountId is null)
            {
                providers.Add(providers[0]);
                providers.RemoveAt(0);
            }
        }
        return providers;
    }
}
