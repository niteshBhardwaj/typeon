using System.ComponentModel;
using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using SessionReason = Microsoft.Win32.SessionSwitchReason;
using TypeOn.Preferences;
using WritingAssistant.Badge;
using WritingAssistant.Engine;
using WritingAssistant.Focus;
using FocusState = WritingAssistant.Focus.FocusState;

namespace WritingAssistant;

public sealed partial class MainWindow : Window
{
    private readonly DispatcherQueueTimer pauseTimer;
    private readonly CheckingPause pause = new();
    private readonly AppExclusions exclusionStore;
    private readonly string[] sessionExclusions;
    private string[] exclusions;
    private bool exclusionsLoaded;
    private readonly FocusMonitor focusMonitor;
    private readonly ParagraphCheckQueue paragraphChecks;
    private readonly InlineUnderline? underline;
    private readonly FocusTrace? trace;
    private readonly DismissedOccurrences dismissed = new();
    private FocusedTarget? currentTarget;
    private FocusedParagraph? currentParagraph;
    private ReviewCandidate? candidate;
    private readonly ReviewDispatcher reviewDispatcher;
    private readonly bool reviewTaskbarForQa;
    private readonly bool draftOnlyForQa;
    private readonly bool testEditorOnly;
    private long reviewRequest;
    private FocusedParagraph? reviewedParagraph;
    private ParagraphPointerClick? pendingParagraphPointer;
    private long paragraphPointerReviewRequest;
    private bool reviewRequested => reviewedParagraph is not null;
    private TrayIcon? tray;
    private bool quitting;
    private bool showingAnalysis;
    private ulong revision;

    internal MainWindow(StartupProfile profile, string[] sessionExclusions, FocusTrace? trace,
        bool checkingEnabled, DomainExclusions sessionDomains, SensitiveData sessionRedaction,
        bool draftOnlyForQa, bool testEditorOnly)
    {
        this.trace = trace;
        string preferencesPath = profile.Directory;
        reviewTaskbarForQa = profile.ReviewForQa;
        this.draftOnlyForQa = draftOnlyForQa;
        this.testEditorOnly = testEditorOnly;
        exclusionStore = profile.ExclusionStore;
        this.sessionExclusions = sessionExclusions;
        this.sessionDomains = sessionDomains;
        this.sessionRedaction = sessionRedaction;
        inference = new(GetInferencePolicy);
        chatGpt = new(Path.Combine(preferencesPath, "chatgpt"), trace is null ? null : message => trace.Policy("ChatGptResponse", message));
        exclusionsLoaded = profile.ExclusionsLoaded;
        exclusions = profile.Exclusions;
        InitializeComponent();
        TypeOnIcon.Apply(this);
        firstUseStatePath = profile.Welcome.Path;
        if (profile.Welcome.Error is { } welcomeError)
            trace?.Policy("FirstUseStateUnavailable", welcomeError);
        InitializeAppearance(profile.Appearance);
        InitializeWritingDot(profile.Dot);
        InitializeSelectionTabs(profile.Tabs);
        InitializeWritingModels(profile.Models);
        InitializeDesktop(profile.Welcome.Value is { Finished: false });
        shortcutPreferences = profile.Shortcuts;
        InitializeShortcuts(profile.ShortcutsLoaded);
        InitializeInlineJumpOption(profile.Jump);
        CheckingToggle.IsOn = checkingEnabled;
        pauseTimer = DispatcherQueue.CreateTimer();
        pauseTimer.IsRepeating = false;
        pauseTimer.Tick += (_, _) =>
        {
            if (pause.IsActive)
            {
                SchedulePauseEnd();
                return;
            }

            EndPause();
            UpdateCheckingState();
        };

        ExcludedApps.Text = string.Join(", ", exclusions);
        if (!exclusionsLoaded)
            ExclusionsStatus.Text = "TypeOn couldn’t load your exclusions. Automatic checking is off. Review and save the list to resume.";
        trace?.Policy(exclusionsLoaded ? "ExclusionsLoaded" : "ExclusionsLoadFailed", exclusions.Length.ToString());
        DispatcherQueue queue = DispatcherQueue;
        reviewDispatcher = new ReviewDispatcher(reviewTaskbarForQa, DarkAppearance);

        try
        {
            underline = new InlineUnderline(trace is null ? null : trace.Underline, hit =>
            {
                if (reviewDispatcher.IsApplyingSuggestion || launcherReview?.IsApplyingSuggestion == true)
                    return;
                long input = Stopwatch.GetTimestamp();
                if (!hit.IsDocument)
                {
                    var click = new ParagraphPointerClick(hit, input);
                    Volatile.Write(ref pendingParagraphPointer, click);
                    trace?.PointerReview("ReviewPointerHover", hit, input);
                    if (!queue.TryEnqueue(DispatcherQueuePriority.High, () => OpenParagraphPointerReview(click)))
                        ClearParagraphPointer(click);
                    return;
                }
                Interlocked.Exchange(ref pendingNotepadPointerClick, input);
                if (!queue.TryEnqueue(DispatcherQueuePriority.High, () => QueueNotepadPointerReview(hit, input)))
                    Interlocked.CompareExchange(ref pendingNotepadPointerClick, 0, input);
            }, (field, foreground) => focusMonitor?.BeginNotepadPointerReview(field, foreground) == true);
        }
        catch (Win32Exception) { }
        paragraphChecks = new ParagraphCheckQueue(check => queue.TryEnqueue(() => PresentAnalysis(check)));
        focusMonitor = new FocusMonitor(observation =>
        {
            trace?.Observe(observation);
            queue.TryEnqueue(() => ObserveFocus(observation));
            if (observation.Paragraph is { } paragraph)
            {
                HostWindow host = paragraph.Field.Window;
                var settings = Volatile.Read(ref writingSnapshot);
                var request = new AnalysisRequest(CheckerClient.SupportedSchemaVersion,
                    FormattableString.Invariant($"{host.ProcessId}:{host.Handle}"), paragraph.Field.RuntimeId,
                    (ulong)paragraph.Revision, settings.Preferences.Locale, paragraph.Text, settings.Version,
                    settings.Preferences.Options, settings.Preferences.LanguageMode);
                if (settings.Account is { } account)
                    paragraphChecks.ScheduleWithGuide(request, (snapshot, token) => AnalyzeWithGuide(snapshot, account, token));
                else
                    paragraphChecks.Schedule(request);
            }
        }, trace is null ? null : trace.Reading,
            target => queue.TryEnqueue(() => UpdateTarget(target)), invalidated: keepNotepad =>
        {
            long notified = trace is null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
            paragraphChecks.Invalidate();
            queue.TryEnqueue(() =>
            {
                candidate = null;
                currentParagraph = null;
                HideWritingDot(notified);
                CancelNotepadUnderlines(keepMarks: keepNotepad);
                UpdateFloatingLauncher();
                if (showingAnalysis && !keepNotepad)
                    ShowFocusStatus(FocusState.Captured);
            });
        }, showUnderlines: underline is null ? null : geometry => queue.TryEnqueue(() => UpdateUnderline(geometry)),
            canAccess: executable => !draftOnlyForQa && (executable is null ? ManagedCheckingAllowed : ManagedAppAllowed(executable)),
            domainExclusions: () => Volatile.Read(ref workAccess).Domains,
            diagnoseFields: trace is not null, showSelection: selection => queue.TryEnqueue(() => ShowSelectionTools(selection)));
        underline?.KeepFrameWhile(focusMonitor.CanKeepNotepadPointerFrame);
        CheckingToggle.Toggled += (_, _) =>
        {
            EndPause();
            UpdateCheckingState();
        };
        Sample.TextChanged += OnDraftChanged;
        InitializeDraftLibrary(preferencesPath);
        InitializeReviewOptions(profile.Review);
        dismissedDocument = new(Path.Combine(preferencesPath,
            reviewTaskbarForQa ? "qa-notepad-dismissals.json" : "notepad-dismissals.json"));
        InitializePreferences(profile.Profiles);
        snippetLibrary = new(preferencesPath);
        InitializeManagedPolicy();
        _ = LoadAiConnections(preferenceLifetime.Token);
        InitializeWorkspace(preferencesPath);
        InitializeFloatingLauncher(profile.Launcher);
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += SystemAppearanceChanged;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += DisplaySettingsChanged;
        systemAppearance.ColorValuesChanged += SystemColorsChanged;
        systemAppearance.TextScaleFactorChanged += TextScaleChanged;
        AppWindow.Closing += OnClosing;
        Closed += (_, _) =>
        {
            trace?.Policy("DesktopClosing", quitting ? "Quit" : "WindowClose");
            Program.RecordLifetime(quitting ? Program.LifetimeEvent.Quit : Program.LifetimeEvent.WindowClose);
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= SystemAppearanceChanged;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= DisplaySettingsChanged;
            if (sessionFallback is not null)
                Microsoft.Win32.SystemEvents.SessionSwitch -= sessionFallback;
            systemAppearance.ColorValuesChanged -= SystemColorsChanged;
            systemAppearance.TextScaleFactorChanged -= TextScaleChanged;
            pauseTimer.Stop();
            liveTimer?.Stop();
            draftMetricsTimer?.Stop();
            syncTimer?.Stop();
            workPolicyTimer?.Stop();
            workRefresh?.Cancel();
            contentRevoked.Cancel();
            inferenceRun?.Cancel();
            chatGptSignIn?.Cancel();
            snippetWindow?.Close();
            rewriteWindow?.Close();
            draftWindow?.EndSession();
            floatingWriter?.Close();
            hostedWriter?.Close();
            voiceWindow?.Close();
            chatWindow?.Dispose();
            guidedWriting?.Close();
            StopWorkspace();
            preferenceLifetime.Cancel();
            CancelNotepadUnderlines();
            reviewDispatcher.Close();
            ShutdownLauncherHome();
            focusMonitor.Dispose();
            paragraphChecks.Dispose();
            showingAnalysis = false;
            floatingLauncher?.Dispose();
            selectionTools?.Dispose();
            HideWritingDot();
            writingDot?.Dispose();
            underline?.Dispose();
            tray?.Dispose();
            trace?.Policy("DesktopClosed");
            Program.RecordLifetime(Program.LifetimeEvent.Closed);
            trace?.Dispose();
        };

        void DisplaySettingsChanged(object? sender, EventArgs args) =>
            queue.TryEnqueue(() =>
            {
                if (launcherShuttingDown || preferenceLifetime.IsCancellationRequested)
                    return;
                floatingLauncher?.RefreshPlacement();
                launcherReview?.RefreshLauncherPlacement();
                draftWindow?.RefreshWriterPlacement(remeasure: true);
                selectionTools?.RefreshPlacement();
                PositionWritingDot();
            });

        void SystemAppearanceChanged(object? sender, Microsoft.Win32.UserPreferenceChangedEventArgs args)
        {
            if (args.Category is Microsoft.Win32.UserPreferenceCategory.Desktop or Microsoft.Win32.UserPreferenceCategory.General)
                DisplaySettingsChanged(sender, args);
            if (args.Category is Microsoft.Win32.UserPreferenceCategory.Accessibility or Microsoft.Win32.UserPreferenceCategory.Color)
                queue.TryEnqueue(() =>
                {
                    if (!preferenceLifetime.IsCancellationRequested)
                        ApplyAppearance();
                });
        }

        void TextScaleChanged(Windows.UI.ViewManagement.UISettings sender, object args) =>
            queue.TryEnqueue(() =>
            {
                if (launcherShuttingDown || preferenceLifetime.IsCancellationRequested)
                    return;
                draftWindow?.RefreshWriterPlacement(remeasure: true);
                selectionTools?.RefreshPlacement();
                ArrangeProofreading(ProofreadLayout.ActualWidth);
                ArrangeToolCards(RevisionCards, RevisionCards.ActualWidth);
                ArrangeToolCards(WorkspaceCards, WorkspaceCards.ActualWidth);
                ArrangeShortcutFields(ShortcutFields.ActualWidth);
                ArrangeSuggestionNavigation(SuggestionNavigation.ActualWidth);
            });

        void SystemColorsChanged(Windows.UI.ViewManagement.UISettings sender, object args) =>
            queue.TryEnqueue(() =>
            {
                if (!preferenceLifetime.IsCancellationRequested && appearanceMode == AppearanceMode.System &&
                    appearanceTheme != ResolveAppearance())
                    ApplyAppearance();
            });
    }

    public void InitializeTray()
    {
        tray = TrayIcon.TryCreate(WinRT.Interop.WindowNative.GetWindowHandle(this),
            command =>
            {
                // The hotkey is dispatched to this UI thread. Keep its foreground request in that message.
                if (command is TrayCommand.Review or TrayCommand.ReviewDocument or TrayCommand.ReviewAtCaret or TrayCommand.Snippets or TrayCommand.CreateSnippet or
                    TrayCommand.Rewrite or TrayCommand.ChatAtFocus or TrayCommand.NextIssue or TrayCommand.PreviousIssue or TrayCommand.UndoInlineDismiss)
                    HandleTrayCommand(command);
                else
                    DispatcherQueue.TryEnqueue(() => HandleTrayCommand(command));
            }, shortcutPreferences, reviewTaskbarForQa);
        if (tray is not null)
            tray.RegistrationUpdated += UpdateTrayStatus;
        var queue = DispatcherQueue;
        if (tray?.ListenForSessionChanges(reason => OnSessionChange(queue, reason)) == true)
            trace?.Policy("SessionWindowRegistered");
        else
        {
            sessionFallback = (_, args) => OnSessionChange(queue, args.Reason);
            Microsoft.Win32.SystemEvents.SessionSwitch += sessionFallback;
            trace?.Policy("SessionSystemEventsFallback");
        }
        UpdateTrayStatus();
        RefreshShortcutEditor();
        UpdateCheckingState();
        RefreshLauncherMode();
    }

    private void UpdateTrayStatus()
    {
        bool registered = tray is { IsRegistered: true };
        trace?.Policy(registered ? "TrayRegistered" : "TrayUnavailable");
        TrayAvailability.Text = registered
            ? "Closing the panel keeps TypeOn running in the notification area."
            : tray is null
                ? "The notification icon is unavailable. Open TypeOn again to return to this panel."
                : "Waiting for the Windows notification area. Open TypeOn again to return to this panel.";
        UpdateShortcutHints();
    }

    private Microsoft.Win32.SessionSwitchEventHandler? sessionFallback;
    private readonly object sessionGate = new();
    private int sessionBlocks;
    private volatile object? activeSession = new();
    private bool SessionSuspended => activeSession is null;

    private void OnSessionChange(DispatcherQueue queue, SessionReason reason)
    {
        // SystemEvents can run off the UI thread. Invalidate pending inserts
        // immediately, even if unlock arrives before the dispatcher runs.
        // Reconnecting a remote session does not necessarily unlock it.
        int block = reason switch
        {
            SessionReason.SessionLock or SessionReason.SessionLogoff or
                SessionReason.SessionUnlock or SessionReason.SessionLogon => 1,
            SessionReason.ConsoleDisconnect or SessionReason.RemoteDisconnect or
                SessionReason.ConsoleConnect or SessionReason.RemoteConnect => 2,
            _ => 0
        };
        if (block == 0) return;
        bool suspend = reason is SessionReason.SessionLock or SessionReason.SessionLogoff or
            SessionReason.ConsoleDisconnect or SessionReason.RemoteDisconnect;
        lock (sessionGate)
        {
            int previous = sessionBlocks;
            sessionBlocks = suspend ? previous | block : previous & ~block;
            if ((previous == 0) == (sessionBlocks == 0)) return;
            if (suspend)
            {
                activeSession = null;
                Interlocked.Increment(ref insertionPolicy);
                Interlocked.Increment(ref rewriteCapture);
            }
            // Only the queued cleanup may reopen access if unlock raced it.
            if (suspend && !cleanupPending)
            {
                cleanupPending = true;
                queue.TryEnqueue(DispatcherQueuePriority.High, ClearSession);
            }
            else if (!suspend && !cleanupPending)
                queue.TryEnqueue(DispatcherQueuePriority.High, ResumeSession);
        }
    }

    private bool cleanupPending;

    private void ClearSession()
    {
        ApiKey.Password = "";
        if (quitting || preferenceLifetime.IsCancellationRequested) return;
        currentParagraph = null;
        previousSnippetParagraph = null;
        candidate = null;
        // A hosted writer returns to the launcher. Its old editor
        // must not remain a shortcut to the pre-lock selection.
        ClearPausedWriter();
        RunningAppPicker.ItemsSource = null;
        launcherDraftSource = null;
        LauncherDraftButton.Visibility = Visibility.Collapsed;
        draftWindow?.EndSession();
        InvalidateInference();
        ConfigureFocus();
        trace?.Policy("SessionSuspended");
        lock (sessionGate) cleanupPending = false;
        ResumeSession();
    }

    private void ResumeSession()
    {
        if (quitting || preferenceLifetime.IsCancellationRequested) return;
        lock (sessionGate)
        {
            if (cleanupPending || sessionBlocks != 0 || !SessionSuspended) return;
            activeSession = new();
        }
        UpdateInferenceControls();
        ConfigureFocus();
        trace?.Policy("SessionResumed");
    }

    private bool CanCheck => CheckingToggle.IsOn && !pause.IsActive && ManagedCheckingAllowed;
    // Exercise real draft checks without ever enabling capture in another application.
    private bool CanInspectApps => !draftOnlyForQa && CanCheck && exclusionsLoaded;

    private void UpdateCheckingState()
    {
        revision++;
        InvalidateInference();
        ResetSampleAnalysis();
        ScheduleLiveCheck();
        PauseChecking.IsEnabled = CheckingToggle.IsOn;
        PauseChecking.Content = pause.IsActive ? "Resume checking" : "Pause for one hour";
        CheckingStatus.Text = pause.IsActive && pause.Until is { } end ? $"Checking paused until {end.ToLocalTime():t}" :
            !CanCheck ? "Checking is off" : draftOnlyForQa ? "Checking the built-in draft only" :
            !exclusionsLoaded ? "Review app exclusions to resume checking in apps" :
            testEditorOnly ? "Checking the test editor only" : "Checking is on";
        ConfigureFocus();
    }

    private void ConfigureFocus()
    {
        Interlocked.Increment(ref insertionPolicy);
        Interlocked.Increment(ref chatCapture);
        Interlocked.Increment(ref rewriteCapture);
        CloseRewriteIfRestricted();
        HideWritingDot();
        RefreshDeskDot();
        chatWindow?.RecheckContext();
        if (documentReviewTarget is { } document && !CanInspectTarget(document))
            CloseReview(restoreEditor: true);
        focusMonitor.Configure(CanInspectApps, AllowedExclusions());
        if (!CanInspectApps || currentTarget is { } target && !CanInspectTarget(target))
        {
            currentTarget = null;
            previousSnippetParagraph = null;
            underline?.Update(null);
            selectionTools?.UpdateAnchor(null);
        }
        UpdateFloatingLauncher();
    }

    private void TogglePause(object sender, RoutedEventArgs args)
    {
        if (pause.IsActive)
            ResumeChecking();
        else
            StartPause();
    }

    private void StartPause()
    {
        if (!CheckingToggle.IsOn)
            return;

        pause.Start();
        SchedulePauseEnd();
        trace?.Policy("PauseStarted", pause.Until?.ToString("O"));
        UpdateCheckingState();
    }

    private void SchedulePauseEnd()
    {
        pauseTimer.Stop();
        pauseTimer.Interval = pause.Remaining;
        pauseTimer.Start();
    }

    private void EndPause()
    {
        if (pause.Until is not null)
            trace?.Policy("PauseEnded");
        pause.Resume();
        pauseTimer.Stop();
    }

    private void ResumeChecking()
    {
        if (!CheckingToggle.IsOn)
            CheckingToggle.IsOn = true;
        else
        {
            EndPause();
            UpdateCheckingState();
        }
    }

    private async void LoadRunningApps(object sender, object args)
    {
        // Enumerate executable names only. Window titles may contain private text.
        var session = activeSession;
        if (session is null) return;
        var names = await Task.Run(() =>
        {
            var apps = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            Process[] running;
            try { running = Process.GetProcesses(); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                return Array.Empty<string>();
            }
            foreach (var process in running)
            {
                using (process)
                {
                    try
                    {
                        if (process.Id != Environment.ProcessId && process.MainWindowHandle != 0 &&
                            process.ProcessName is { Length: > 0 } name && !name.Contains(','))
                            apps.Add(name + ".exe");
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException) { }
                }
            }
            return apps.ToArray();
        });
        if (quitting || !RunningAppPicker.IsDropDownOpen || !ReferenceEquals(session, activeSession)) return;
        RunningAppPicker.ItemsSource = names;
        if (names.Length == 0) ExclusionsStatus.Text = "No apps found. Browse or enter an executable name.";
    }

    private void AddRunningApp(object sender, RoutedEventArgs args)
    {
        if (RunningAppPicker.SelectedItem is not string app)
        {
            ExclusionsStatus.Text = "Choose a running app first.";
            return;
        }
        QueueExclusion(app);
    }

    private async void BrowseExcludedApp(object sender, RoutedEventArgs args)
    {
        int generation = accountGeneration;
        var session = activeSession;
        if (session is null) return;
        try
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(
                Microsoft.UI.Win32Interop.GetWindowIdFromWindow(WritingSurfaceHandle));
            picker.FileTypeFilter.Add(".exe");
            var file = await picker.PickSingleFileAsync();
            if (file is null || quitting || generation != accountGeneration || !ReferenceEquals(session, activeSession)) return;
            var app = Path.GetFileName(file.Path);
            if (!app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || app.Contains(','))
            {
                ExclusionsStatus.Text = "Choose an executable without commas in its name.";
                return;
            }
            QueueExclusion(app);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            ExclusionsStatus.Text = "Could not open the picker. Enter the executable name instead.";
        }
    }

    private void QueueExclusion(string app)
    {
        ExcludedApps.Text = string.Join(", ", AppExclusions.Normalize(ExcludedApps.Text.Split(',').Append(app).ToArray()));
        ExclusionsStatus.Text = "Save exclusions to apply your changes.";
    }

    private void SaveExclusions(object sender, RoutedEventArgs args)
    {
        string[] proposed = AppExclusions.Normalize(ExcludedApps.Text.Split(','));
        if (proposed.Any(name => name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or ".."))
        {
            ExclusionsStatus.Text = "Enter executable names such as notepad.exe. Separate names with commas.";
            return;
        }

        SaveExclusions(proposed);
    }

    private bool SaveExclusions(string[] proposed)
    {
        bool saved = exclusionStore.TrySave(proposed);
        if (saved)
        {
            exclusions = proposed;
            exclusionsLoaded = true;
            ExcludedApps.Text = string.Join(", ", exclusions);
        }
        else
            exclusions = AppExclusions.Normalize(exclusions.Concat(proposed));

        ExclusionsStatus.Text = saved ? "Exclusions saved." : "TypeOn couldn’t save the list. App blocks remain in effect for this session.";
        ConfigureFocus();
        trace?.Policy(saved ? "ExclusionsSaved" : "ExclusionsSaveFailed", exclusions.Length.ToString());
        return saved;
    }

    private void UpdateTarget(FocusedTarget? target)
    {
        currentTarget = target is { } fieldTarget && CanInspectTarget(fieldTarget) ? target : null;
        PositionWritingDot();
        UpdateFloatingLauncher();
    }

    private void UpdateUnderline(UnderlineGeometry? geometry)
    {
        if (geometry is null || !CanInspectApps)
            underline?.Update(null, mayKeepFrame: CanInspectApps);
        else
        {
            focusMonitor.UseCurrentRevision(geometry.Revision, () => underline?.Update(geometry));
            OpenInlineFromShortcut(geometry);
        }
    }

    private void ShowFocusStatus(FocusState state)
    {
        showingAnalysis = false;
        FocusStatus.Text = state switch
        {
            FocusState.Disabled when pause.IsActive => "Automatic checking is paused.",
            FocusState.Disabled => "Automatic checking is off.",
            FocusState.SelfOwned => "TypeOn skips its own fields.",
            FocusState.Excluded => "Checking is off in the active app.",
            FocusState.ExcludedDomain => "Checking is off on this site or its domain could not be verified.",
            FocusState.Delegated => "Open the TypeOn add-in to review in Word.",
            FocusState.UnsupportedHost => "Automatic checking is unavailable in the active app.",
            FocusState.Protected => "Checking is off in this protected field.",
            FocusState.Unavailable => "TypeOn can’t access the active field.",
            FocusState.Captured or FocusState.Editable => "TypeOn is following the active text field.",
            _ => "Waiting for an editable field.",
        };
    }

    private void ObserveFocus(FocusObservation observation)
    {
        FocusedParagraph? literal = null;
        FocusedParagraph? preceding = null;
        bool accepted = false;
        focusMonitor.UseCurrentRevision(observation.Revision, () =>
        {
            accepted = true;
            currentParagraph = observation.Paragraph;
            if (pendingInlineShortcut is { } shortcut && (observation.Window != shortcut.Window ||
                observation.State is not (FocusState.Captured or FocusState.Changed)))
                pendingInlineShortcut = null;
            if (pendingNotepadIssueJump is { } jump && (observation.Window != jump.Window ||
                observation.Paragraph is { } navigated && (navigated.NativeWindow != jump.Editor || navigated.NotepadCaret != jump.Caret)))
                CancelNotepadIssueJump();
            if (pendingKeyboardReview is not null)
                CancelKeyboardReviewOnFocusChange(observation);
            if (currentParagraph is { } paragraph)
            {
                dismissed.Get(paragraph);
                if (previousSnippetParagraph is { } prior && prior.Field == paragraph.Field &&
                    SnippetInsertion.CouldTrigger(prior.Text, paragraph.Text))
                    (literal, preceding) = (paragraph, prior);
            }
            previousSnippetParagraph = currentParagraph;
            if (observation.Paragraph is not { } focused || markedNotepadDocument is not { } marks ||
                focused.Field != marks.Document.Field || focused.NativeWindow != marks.Document.NativeWindow)
                ShowFocusStatus(observation.State);
        });
        if (literal is not null && preceding is not null)
            _ = OpenSnippetsAtFocusAsync(literal, preceding);
        if (accepted)
        {
            if (observation.Paragraph is not null)
                UpdateFloatingLauncher();
            if (reviewedParagraph is { } reviewed && paragraphPointerReviewRequest == reviewRequest &&
                observation.State != FocusState.Changed)
            {
                if (observation.Paragraph is not { } paragraph || !SameReviewedField(reviewed, paragraph))
                    CloseReview(restoreEditor: false);
                else if (reviewed.Text != paragraph.Text)
                    _ = reviewDispatcher.Run(card => card.CloseChangedParagraph(reviewed));
            }
            OpenDocumentFromShortcut(observation);
            snippetWindow?.CheckDormantDraft(observation);
            rewriteWindow?.Observe(observation);
            draftWindow?.Observe(observation);
            ScheduleWritingDot(observation);
        }
    }

    private void PresentAnalysis(ParagraphCheck check)
    {
        if (check.Request.PreferencesVersion != writingSnapshot.Version)
            return;
        bool published = false;
        focusMonitor.UseCurrentRevision((long)check.Request.Revision, () =>
        {
            published = paragraphChecks.TryPublish(check, accepted =>
            {
                if (currentTarget is { } target && !CanInspectTarget(target) ||
                    currentParagraph is not { } snapshot || snapshot.Revision != (long)accepted.Request.Revision ||
                    snapshot.Field.RuntimeId != accepted.Request.ParagraphId)
                    return;

                var hidden = dismissed.Get(snapshot);
                var masked = ContentRedaction.Apply(snapshot.Text, Volatile.Read(ref workAccess).Redact);
                var result = accepted.Result;
                Suggestion[] suggestions = result?.Suggestions.Where(item => hidden?.Contains(item.OccurrenceId) != true &&
                    !masked.Intersects(item.Start, item.End)).ToArray() ?? [];
                ToneFinding[] tones = result?.Tones ?? [];
                if (result?.Guide?.BrandTone is { } brand)
                    tones = [.. tones, new($"Brand tone · {brand.Profile}", brand.Describe())];
                ImpactNote? impact = result?.Impact;
                candidate = result is null ? null : new(snapshot, suggestions, tones, impact, result.Guide);
                if (result is null || currentTarget is not { } activeTarget || !ChecksNotepadDocument(snapshot, activeTarget))
                    TrackParagraphUnderlines(snapshot, suggestions);
                if (currentTarget is { } documentTarget && ChecksNotepadDocument(snapshot, documentTarget) && result is not null)
                    return;
                showingAnalysis = true;
                FocusStatus.Text = (accepted.Result is null ? (int?)null : suggestions.Length) switch
                {
                    null => "The writing engine is unavailable for the active field.",
                    0 => "No suggestions in the active field.",
                    1 => "1 suggestion in the active field.",
                    int count => $"{count} suggestions in the active field.",
                };
                if (tones.Length > 0)
                    FocusStatus.Text += " Open review for tone details.";
                if (impact is not null)
                    FocusStatus.Text += " A delivery note is available in review.";
                if (LanguageLabel(result?.Language) is { } language)
                    FocusStatus.Text += $" {language}.";
                if (result?.Guide is { } guide)
                    FocusStatus.Text += $" Style guide {guide.Organization}/{guide.Group} · version {guide.Version}.";
            });
        });
        if (published)
        {
            trace?.Analysis(check);
            OpenRefreshedFloatingReview();
            CompleteWaitingLauncherReview();
            OpenRefreshedKeyboardReview();
            if ((underline is not null || floatingLauncher is not null) && check.Result is not null && currentParagraph is { } origin &&
                origin.Revision == (long)check.Request.Revision && currentTarget is { } target &&
                ChecksNotepadDocument(origin, target) && CanInspectTarget(target))
                _ = CheckNotepadUnderlines(origin, target);
            UpdateFloatingLauncher();
        }
    }

    private sealed record ParagraphPointerClick(UnderlineClick Hit, long Input);

    private void ClearParagraphPointer(ParagraphPointerClick click) =>
        Interlocked.CompareExchange(ref pendingParagraphPointer, null, click);

    private void OpenParagraphPointerReview(ParagraphPointerClick click)
    {
        if (!ReferenceEquals(Volatile.Read(ref pendingParagraphPointer), click))
            return;
        if (!TryOpenReview("Underline", input: click.Input, underlineHit: click.Hit, pointer: click))
        {
            trace?.PointerReview("ReviewPointerRejected", click.Hit);
            ClearParagraphPointer(click);
        }
    }

    private bool IsParagraphPointerPending(FieldIdentity field) =>
        Volatile.Read(ref pendingParagraphPointer)?.Hit.Field == field;

    internal static bool SameReviewedField(FocusedParagraph reviewed, FocusedParagraph next) =>
        reviewed.Field == next.Field && reviewed.NativeWindow == next.NativeWindow && reviewed.CopyOnly == next.CopyOnly;

    private bool TryOpenReview(string trigger, FocusedTarget? clicked = null, long input = 0, UnderlineClick? underlineHit = null,
        ParagraphPointerClick? pointer = null, LauncherPopup? launcherPopup = null)
    {
        if (input == 0)
            input = Stopwatch.GetTimestamp();
        if (pointer is null && reviewedParagraph is { } reviewed)
        {
            // A host can reuse the same UI Automation field for another draft.
            if (launcherPopup is null && trigger != "Underline" && (currentParagraph is not { } active || active.Revision == reviewed.Revision))
            {
                if (trigger == "Keyboard")
                    _ = reviewDispatcher.Run(card => card.CloseCard(restoreEditor: true));
                return true;
            }

            trace?.Review("ReviewSuperseded", reviewed);
            CloseReview(restoreEditor: false);
        }
        if (underlineHit is { IsDocument: true } documentHit)
        {
            if (markedNotepadDocument is not { Document: { } marked } marks || marked.Field != documentHit.Field ||
                !marks.Spans.Contains(documentHit.Span) || currentTarget is not { } documentTarget ||
                documentTarget.Field != marked.Field || !CanInspectTarget(documentTarget))
                return false;
            var span = documentHit.Span;
            if (currentParagraph is not { } origin || origin.Revision != documentHit.Revision || origin.NativeWindow != marked.NativeWindow)
                return false;
            bool currentMark = false;
            focusMonitor.UseCurrentRevision(origin.Revision, () => currentMark = NativeEditHost.IsActive(origin));
            if (!currentMark) return false;
            int? offset = CurrentNotepadParagraphStart(origin, marked.Text);
            if (offset is int start && candidate is { } activeParagraph && activeParagraph.Snapshot.Revision == origin.Revision &&
                activeParagraph.Suggestions.Any(item => item.Start + start == span.Start && item.End + start == span.End && item.Original == span.Original))
                underlineHit = documentHit with { Span = span with { Start = span.Start - start, End = span.End - start }, IsDocument = false };
            else
            {
                trace?.Review($"ReviewInputDocument{trigger}", origin, input);
                _ = OpenDocumentReview(origin, documentTarget, new(marks, span, documentHit.Anchor, Pointer: false));
                return true;
            }
        }

        if (candidate is not { } item || currentTarget is not { } target || !CanInspectTarget(target) ||
            target.Field != item.Snapshot.Field || (clicked is { } clickedTarget && clickedTarget.Field != target.Field))
            return false;

        int initialSuggestion = 0;
        if (underlineHit is { } hit)
        {
            if (hit.Field != target.Field || hit.Revision != item.Snapshot.Revision)
                return false;
            initialSuggestion = Array.FindIndex(item.Suggestions, suggestion => suggestion.Start == hit.Span.Start &&
                suggestion.End == hit.Span.End && suggestion.Original == hit.Span.Original);
            if (initialSuggestion < 0 || dismissed.Get(item.Snapshot)?.Contains(item.Suggestions[initialSuggestion].OccurrenceId) == true)
                return false;
        }

        bool current = false;
        focusMonitor.UseCurrentRevision(item.Snapshot.Revision, () => current = NativeEditHost.IsActive(item.Snapshot));
        if (!current)
            return false;

        trace?.Review("ReviewInput" + trigger, item.Snapshot, input);
        if (clicked is not null && underlineHit is null && item.Suggestions.Length == 0 && item.Tones.Length == 0 && item.Impact is null &&
            markedNotepadDocument is { Count: > 0, Document: { } checkedDocument } && checkedDocument.Field == item.Snapshot.Field &&
            checkedDocument.Revision == item.Snapshot.Revision)
        {
            _ = OpenDocumentReview(item.Snapshot, target, popup: launcherPopup);
            return true;
        }
        var improve = ImproveAction(item.Snapshot, target);
        DispatcherQueue queue = DispatcherQueue;
        long request = Interlocked.Increment(ref reviewRequest);
        if (pointer is not null)
            paragraphPointerReviewRequest = request;
        documentReviewTarget = null;
        int rewriteAccount = accountGeneration;
        Action? rewrite = CanRewrite(target) ? () => queue.TryEnqueue(() =>
        {
            if (rewriteAccount == accountGeneration)
                _ = OpenRewriteAsync(item.Snapshot, target);
        }) : null;
        Action? chat = profiles?.Active is not null && AllowsFeature(ManagedFeature.Ai) ? () => queue.TryEnqueue(() =>
        {
            if (rewriteAccount == accountGeneration)
                OpenChat(item.Snapshot, target, restoreFocus: true);
        }) : null;
        reviewedParagraph = item.Snapshot;
        reviewedLauncherPopup = launcherPopup;
        void FinishRequest() => queue.TryEnqueue(() =>
        {
            if (request == reviewRequest)
            {
                reviewedParagraph = null;
                reviewedLauncherPopup = null;
            }
        });
        bool CurrentRequest() => request == Interlocked.Read(ref reviewRequest) && ManagedTargetAllowed(target);
        bool StillActive() => CurrentRequest() && NativeEditHost.IsActive(item.Snapshot) &&
            (pointer is null || ReferenceEquals(Volatile.Read(ref pendingParagraphPointer), pointer));
        void DismissSuggestions(IReadOnlyCollection<string> occurrences)
        {
            dismissed.AddMany(item.Snapshot, occurrences);
            if (candidate is { } current && current.Snapshot.Field == item.Snapshot.Field &&
                current.Snapshot.Text == item.Snapshot.Text)
            {
                candidate = current with { Suggestions = current.Suggestions.Where(suggestion =>
                    !occurrences.Contains(suggestion.OccurrenceId)).ToArray() };
                if (!ChecksNotepadDocument(current.Snapshot, target))
                {
                    underline?.Update(null);
                    TrackParagraphUnderlines(current.Snapshot, candidate.Suggestions);
                }
                UpdateFloatingLauncher();
            }
        }
        Func<Task<bool>>? verifyGuide = item.Guide is { } guide && writingSnapshot.Account is { } guideAccount
            ? () => IsGuideCurrent(guideAccount, guide) : null;
        Action? recordCorrection = CorrectionRecorder(queue);
        var afterNotepadAccept = ContinueNotepadReview(item.Snapshot, target, request);
        var dismissAndContinue = DismissAndContinueNotepadReview(item.Snapshot, target, request);
        Action? reviewDocument = target.Executable.Equals("notepad", StringComparison.OrdinalIgnoreCase) &&
            item.Snapshot.NativeWindow != 0 ? () => queue.TryEnqueue(() => _ = OpenDocumentReview(item.Snapshot, target)) : null;
        _ = UseReviewWindow(launcherPopup, card =>
        {
            try
            {
                if (!StillActive())
                {
                    if (pointer is not null)
                        trace?.PointerReview("ReviewPointerCancelled", pointer.Hit);
                    FinishRequest();
                    if (launcherPopup is not null)
                        queue.TryEnqueue(() => CancelLauncherPopup(launcherPopup));
                    return;
                }

                void Prepare() => card.Prepare(item.Snapshot, item.Suggestions, item.Tones, item.Impact, target,
                    (occurrences, _) => Task.FromResult(queue.TryEnqueue(() => DismissSuggestions(occurrences))),
                    () => queue.TryEnqueue(StartPause),
                    () => RunReviewSetting(queue, () => CurrentRequest() &&
                        SaveExclusions(AppExclusions.Normalize(exclusions.Append(target.Executable + ".exe")))),
                    word => RunReviewSetting(queue, () => CurrentRequest() && AddReviewWord(word)),
                    trace is null ? null : kind => trace.Review(kind, item.Snapshot), CurrentRequest, FinishRequest, rewrite, chat,
                    verifyGuide, recordCorrection, initialSuggestion, reviewDocument, improve: improve, anchor: underlineHit?.Anchor,
                    afterNotepadAccept: afterNotepadAccept, dismissAndContinue: dismissAndContinue, pointerInline: trigger == "Underline",
                    pointerWindow: target.Executable.Equals("notepad", StringComparison.OrdinalIgnoreCase) ?
                        (window, open) => focusMonitor.SetNotepadPointerReviewWindow(target.Field, window, open) : null,
                    pointerSwitchPending: pointer is not null ? () => IsParagraphPointerPending(target.Field) : null,
                    launcherPopup: launcherPopup, afterLauncherAccept: launcherPopup is not null ?
                        () => queue.TryEnqueue(() => RefreshFloatingReviewAfterAccept(item.Snapshot, launcherPopup, request)) : null,
                    previewRedaction: Volatile.Read(ref workAccess).Redact);

                bool retargeted = pointer is not null && card.TryRetargetParagraphPointer(item.Snapshot, Prepare);
                if (!retargeted)
                {
                    if (pointer is not null)
                        card.CloseCard(restoreEditor: false);
                    Prepare();
                }
                if (!StillActive() && !(launcherPopup is not null && CurrentRequest() && card.OwnsLauncherFocus))
                {
                    // A newer click will replace an already-visible card using its own validated snapshot.
                    if (!retargeted || !CurrentRequest() || !IsParagraphPointerPending(target.Field) || !NativeEditHost.IsActive(item.Snapshot))
                        card.CloseCard(restoreEditor: false);
                    return;
                }

                if (retargeted)
                {
                    trace?.PointerReview("ReviewPointerRetargeted", pointer!.Hit);
                    return;
                }
                trace?.Review($"ReviewOpenedFrom{trigger}", item.Snapshot);
                if (launcherPopup is not null)
                    queue.TryEnqueue(() => FloatingReviewOpened(request));
                card.Open();
            }
            finally
            {
                if (pointer is not null)
                    ClearParagraphPointer(pointer);
            }
        });
        return true;
    }

    private void CloseReviewForPreferences() => CloseReview(restoreEditor: true);

    private void CloseReview(bool restoreEditor)
    {
        if (reviewedParagraph is not { } reviewed)
            return;
        Interlocked.Increment(ref reviewRequest);
        reviewedParagraph = null;
        var popup = reviewedLauncherPopup;
        reviewedLauncherPopup = null;
        documentReviewTarget = null;
        _ = UseReviewWindow(popup, card => card.CloseReviewFromWorkspace(restoreEditor, reviewed));
    }

    private static Task<bool> RunReviewSetting(DispatcherQueue queue, Func<bool> action)
    {
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!queue.TryEnqueue(() => result.SetResult(action())))
            result.SetResult(false);
        return result.Task;
    }

    private static string? LanguageLabel(string? tag) => tag switch
    {
        null => null,
        "mixed" => "Mixed languages",
        "und" => "Language undetermined",
        _ => PreferenceState.Languages.FirstOrDefault(language => language.Tag == tag).Label
    };

    private void HandleTrayCommand(TrayCommand command)
    {
        switch (command)
        {
            case TrayCommand.Open:
                OpenWritingDesk();
                break;
            case TrayCommand.Review:
                CancelNotepadIssueJump();
                pendingDocumentShortcut = null;
                if (!RefreshNotepadReview() && !TryOpenReview("Keyboard") && !RefreshActiveReview())
                    OpenLauncherHome(LauncherDestination.Suggestions);
                break;
            case TrayCommand.ReviewDocument:
                CancelNotepadIssueJump();
                RequestDocumentShortcut();
                break;
            case TrayCommand.ReviewAtCaret:
                RequestInlineShortcut();
                break;
            case TrayCommand.NextIssue:
            case TrayCommand.PreviousIssue:
                _ = RequestNotepadIssueJump(command == TrayCommand.NextIssue);
                break;
            case TrayCommand.UndoInlineDismiss:
                _ = RequestNotepadIssueJump(forward: true, undoDismissal: true);
                break;
            case TrayCommand.Enable:
                ResumeChecking();
                break;
            case TrayCommand.Pause:
                StartPause();
                break;
            case TrayCommand.Settings:
                OpenLauncherHome(LauncherDestination.Privacy);
                break;
            case TrayCommand.Snippets:
                _ = OpenSnippetsAtFocusAsync(previousSnippetParagraph);
                break;
            case TrayCommand.CreateSnippet:
                OpenSnippets(null, true);
                break;
            case TrayCommand.Rewrite:
                OpenRewriteAtFocus();
                break;
            case TrayCommand.ChatAtFocus:
                OpenChatAtFocus();
                break;
            case TrayCommand.Chat:
                OpenChat();
                break;
            case TrayCommand.Workspace:
                OpenWorkspace();
                break;
            case TrayCommand.Quit:
                RequestQuit();
                break;
        }
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (quitting)
            return;
        if (tray is { IsRegistered: true } || FloatingLauncherActive)
        {
            args.Cancel = true;
            sender.Hide();
            UpdateFloatingLauncherVisibility();
            trace?.Policy("DesktopHidden");
        }
        else if (HasUnsavedDraft || draftCommandRunning || !PendingPreferenceSaves.IsCompletedSuccessfully)
        {
            args.Cancel = true;
            DispatcherQueue.TryEnqueue(RequestQuit);
        }
    }

    private sealed record ReviewCandidate(FocusedParagraph Snapshot, Suggestion[] Suggestions, ToneFinding[] Tones,
        ImpactNote? Impact, GuideFinding? Guide);
}
