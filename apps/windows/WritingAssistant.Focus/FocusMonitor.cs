using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using TypeOn.Preferences;

namespace WritingAssistant.Focus;

public enum FocusState
{
    Disabled,
    NoEditableField,
    SelfOwned,
    Excluded,
    ExcludedDomain,
    Delegated,
    Protected,
    Unavailable,
    Changed,
    Editable,
    Captured,
    UnsupportedHost,
}

public readonly record struct HostWindow(nint Handle, int ProcessId);
public readonly record struct FieldIdentity(HostWindow Window, string RuntimeId);
public readonly record struct FocusedTarget(FieldIdentity Field, string Executable, Rectangle Bounds, string[]? DocumentHosts = null)
{
    public Rectangle? Caret { get; init; }
}
public readonly record struct WritingSelectionAnchor(FieldIdentity Field, long Revision, Rectangle Bounds, Rectangle FirstLine);
public sealed record FocusedParagraph(FieldIdentity Field, long Revision, string Text, nint NativeWindow = 0,
    int? NotepadCaret = null)
{
    internal int? NativeParagraphStart { get; init; }
    internal RichEditRuns? Formatting { get; init; }
    internal string? NotepadReopenIdentity { get; init; }
    internal OutlookDraft? Outlook { get; init; }
    public bool CopyOnly { get; init; }
    public bool UsesComposerPaste { get; internal init; }
    internal string[]? ChromeHosts { get; init; }
    public bool IsChromeComposer => UsesComposerPaste && ChromeHosts is { Length: > 0 };
    internal bool FlowPage { get; init; }
    internal bool? VideoRightToLeft { get; init; }
    public bool IsVideoComposer => IsChromeComposer && FlowPage && ChromeHosts is ["labs.google" or "flow.google.com"];
    public bool IsFlowComposer => IsVideoComposer || IsChromeComposer && ChromeHosts is ["flow.google.com"];
    // Exact accessible labels only. A word such as "video" can also occur in
    // search, project titles and other fields on this same origin.
    private static readonly HashSet<string> VideoLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "Describe the video you want", "Describe the video that you want",
        "Describe your video", "Describe the video you want to create", "Describe a video",
        "Describe el vídeo que quieres", "Describe el video que quieres",
        "Décrivez la vidéo que vous souhaitez créer", "Descreva o vídeo que você quer criar",
        "Descrivi il video che vuoi", "描述您想要的视频", "作成したい動画の説明を入力",
        "बताएं कि आपको किस तरह का वीडियो चाहिए", "يُرجى وصف الفيديو المطلوب",
        "Décrivez la vidéo que vous souhaitez", "Décrivez la vidéo que vous voulez",
        "Beschreibe das gewünschte Video", "Beschreiben Sie das gewünschte Video",
        "Descreva o vídeo que você quer", "Descreva o vídeo que você deseja",
        "Descrivi il video che desideri",
        "आप जो वीडियो चाहते हैं उसका वर्णन करें", "अपने मनचाहे वीडियो का वर्णन करें",
        "作成したい動画の説明を入力してください", "作成したい動画を説明してください",
        "원하는 동영상을 설명하세요", "描述你想要的视频", "描述你想要的影片",
        "صِف الفيديو الذي تريده", "صف الفيديو الذي تريده"
    };

    internal static bool IsFlowPage(string? url, string? fieldName = null)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return false;
        // The current Flow homepage and Create Video use the same host.
        // Match the accessible label, never the user's prompt or page text.
        if (uri.Host == "flow.google.com")
        {
            if (fieldName is not { Length: > 0 and <= 128 }) return false;
            string label = fieldName.Trim().TrimEnd('.', '…', '。').TrimEnd();
            return VideoLabels.Contains(label);
        }
        return uri.Host == "labs.google" && uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Contains("flow", StringComparer.OrdinalIgnoreCase);
    }
    internal static bool SupportsWebComposer(string name) =>
        name.Equals("chrome", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("msedge", StringComparison.OrdinalIgnoreCase);
    public bool IsGmailComposer => IsChromeComposer && ChromeHosts is ["mail.google.com"];
    internal TextExcerpt? Excerpt { get; init; }
    internal string ComposerText => Excerpt?.Draft ?? Text;
    public string? OutlookSurface => Outlook?.Surface.ToString();
}
public sealed record FocusObservation(long Revision, FocusState State, HostWindow? Window, FocusedParagraph? Paragraph = null)
{
    public string? FieldDiagnostic { get; init; }
}

internal enum FocusChange { Reset, Focus, Selection, Text }

public sealed class FocusMonitor : IDisposable
{
    private const int BoundsRefreshMilliseconds = 100;
    private const int IdleRefreshMilliseconds = 300;
    // Use the paragraph checker's quiet period for capture too. An earlier
    // UIA read can block the editor just as the next character arrives.
    private const int EditQuietMilliseconds = 100;
    private long? pendingEditAt;
    private readonly object gate = new();
    private readonly AutoResetEvent pending = new(false);
    private readonly Func<Action<FocusChange>, IFocusSource> openSource;
    private readonly Action<FocusObservation> observe;
    private readonly Action<long, FieldIdentity>? reading;
    private readonly Action<FocusedTarget?>? showTarget;
    private readonly Action<bool>? invalidated;
    private readonly Action<UnderlineGeometry?>? showUnderlines;
    private readonly Action<WritingSelectionAnchor?>? showSelection;
    private readonly Func<string?, bool>? canAccess;
    private readonly Func<DomainExclusions>? domainExclusions;
    private readonly bool diagnoseFields;
    private readonly int ownProcessId;
    private Policy policy = new(false, new(StringComparer.OrdinalIgnoreCase));
    private long revision;
    private bool stopped;
    private bool retryCapture;
    private TrackedField? tracked;
    private FocusedTarget? reportedTarget;
    private (long Revision, FieldIdentity Field, Rectangle Bounds, Rectangle Raw, Rectangle Displayed, long Time)? browserCaret;
    private WritingSelectionAnchor? reportedSelection;
    private long selectionCheckedAt;
    private (FocusedParagraph Snapshot, PreparedParagraph Source)? captured;
    private UnderlineRequest? underlineRequest;
    private (FieldIdentity Field, long Started, nint Card)? notepadPointerOpening;
    private bool verifyRetainedNotepadText;
    private sealed record UnderlineRequest(long Revision, string ParagraphId, UnderlineSpan[] Spans, string? DocumentText, bool LocateCaret,
        (FieldIdentity Field, nint Editor)? NotepadEditor);

    public FocusMonitor(Action<FocusObservation> observe, Action<long, FieldIdentity>? reading = null,
        Action<FocusedTarget?>? showTarget = null, Action<bool>? invalidated = null, Action<UnderlineGeometry?>? showUnderlines = null,
        Func<string?, bool>? canAccess = null, Func<DomainExclusions>? domainExclusions = null, bool diagnoseFields = false,
        Action<WritingSelectionAnchor?>? showSelection = null)
        : this(signal => new WindowsFocusSource(signal), Environment.ProcessId, observe, reading, showTarget, invalidated, showUnderlines,
            canAccess, domainExclusions, diagnoseFields, showSelection)
    {
    }

    internal FocusMonitor(Func<Action, IFocusSource> openSource, int ownProcessId,
        Action<FocusObservation> observe, Action<long, FieldIdentity>? reading = null,
        Action<FocusedTarget?>? showTarget = null, Action? invalidated = null, Action<UnderlineGeometry?>? showUnderlines = null,
        Func<string?, bool>? canAccess = null, Func<DomainExclusions>? domainExclusions = null, bool diagnoseFields = false)
        : this(signal => openSource(() => signal(FocusChange.Reset)), ownProcessId, observe, reading, showTarget,
            _ => invalidated?.Invoke(), showUnderlines, canAccess, domainExclusions, diagnoseFields)
    {
    }

    internal FocusMonitor(Func<Action<FocusChange>, IFocusSource> openSource, int ownProcessId,
        Action<FocusObservation> observe, Action<long, FieldIdentity>? reading = null,
        Action<FocusedTarget?>? showTarget = null, Action<bool>? invalidated = null, Action<UnderlineGeometry?>? showUnderlines = null,
        Func<string?, bool>? canAccess = null, Func<DomainExclusions>? domainExclusions = null, bool diagnoseFields = false,
        Action<WritingSelectionAnchor?>? showSelection = null)
    {
        this.openSource = openSource;
        this.ownProcessId = ownProcessId;
        this.observe = observe;
        this.reading = reading;
        this.showTarget = showTarget;
        this.invalidated = invalidated;
        this.showUnderlines = showUnderlines;
        this.showSelection = showSelection;
        this.canAccess = canAccess;
        this.domainExclusions = domainExclusions;
        this.diagnoseFields = diagnoseFields;
        var worker = new Thread(Run) { IsBackground = true, Name = "TypeOn UI Automation" };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
    }

    public void Configure(bool enabled, IEnumerable<string> excludedApps)
    {
        var exclusions = new HashSet<string>(excludedApps.Select(AppExclusions.ExecutableName)
            .Where(name => name.Length > 0), StringComparer.OrdinalIgnoreCase);

        lock (gate)
        {
            if (stopped || (policy.Enabled == enabled && policy.Exclusions.SetEquals(exclusions)))
                return;

            policy = new(enabled, exclusions);
            Invalidate();
        }
    }

    public void Invalidate() => Invalidate(FocusChange.Reset);

    // A provider may deliver the focus event before it finishes replacing a
    // paragraph and omit the text event entirely. Use the regular edit quiet
    // period so an immediate native Undo is included in the next capture.
    public void NotifyEditApplied() => Invalidate(FocusChange.Text);

    public bool BeginNotepadPointerReview(FieldIdentity field, nint? foreground = null)
    {
        lock (gate)
        {
            if (stopped || underlineRequest?.NotepadEditor is not { } editor || editor.Field != field)
                return false;
            nint card = notepadPointerOpening is { } opening && opening.Field == field ? opening.Card : 0;
            if (foreground is { } active && active != field.Window.Handle && (card == 0 || card != active))
                return false;

            notepadPointerOpening = (field, Stopwatch.GetTimestamp(), card);
            return true;
        }
    }

    public void SetNotepadPointerReviewWindow(FieldIdentity field, nint window, bool open)
    {
        lock (gate)
        {
            if (stopped || notepadPointerOpening is not { } opening || opening.Field != field)
                return;
            if (open)
                notepadPointerOpening = (field, opening.Started, window);
            else if (opening.Card == window)
                notepadPointerOpening = IsOpeningNotepadPointerReview(field) ? (field, opening.Started, 0) : null;
        }
    }

    public bool CanKeepNotepadPointerFrame(FieldIdentity field, nint foreground)
    {
        lock (gate)
            return !stopped && underlineRequest?.NotepadEditor is { } editor && editor.Field == field &&
                IsNotepadPointerReviewWindow(field, foreground);
    }

    private bool IsOpeningNotepadPointerReview(FieldIdentity field) => notepadPointerOpening is { } opening &&
        opening.Field == field && Stopwatch.GetElapsedTime(opening.Started) < TimeSpan.FromMilliseconds(650);

    private bool IsNotepadPointerReviewWindow(FieldIdentity field, nint foreground) => IsOpeningNotepadPointerReview(field) ||
        (notepadPointerOpening is { Card: not 0 } opening && opening.Field == field && opening.Card == foreground);

    private bool IsNotepadPointerHandoff(HostWindow host)
    {
        lock (gate)
            return host.ProcessId == ownProcessId && underlineRequest?.NotepadEditor is { } editor &&
                IsNotepadPointerReviewWindow(editor.Field, host.Handle);
    }

    private void Invalidate(FocusChange change)
    {
        lock (gate)
        {
            if (stopped)
                return;

            revision++;
            ReportSelection(null, revision);
            // Notepad can send focus or text notifications while moving the caret. Recheck
            // the editor and the document before replacing its already verified marks.
            bool keepNotepad = underlineRequest?.NotepadEditor is not null && change != FocusChange.Reset;
            // Revoke the old revision immediately. Let the host finish a burst
            // of selection and text events before asking it for new content.
            // Retained Notepad marks require immediate revalidation.
            pendingEditAt = policy.Enabled && !keepNotepad && change is FocusChange.Text or FocusChange.Selection
                ? Stopwatch.GetTimestamp() : null;
            if (keepNotepad)
            {
                underlineRequest = underlineRequest! with { Revision = revision };
                verifyRetainedNotepadText |= change is FocusChange.Text or FocusChange.Focus;
            }
            else
                ClearUnderlines();
            invalidated?.Invoke(keepNotepad);
            pending.Set();
        }
    }

    private void Run()
    {
        try
        {
            using IFocusSource source = openSource(Invalidate);
            long refreshedRevision = -1;
            long lastBoundsRefresh = Stopwatch.GetTimestamp();
            while (true)
            {
                bool signaled = pending.WaitOne(tracked is null && !retryCapture ? Timeout.Infinite : BoundsRefreshMilliseconds);
                Policy currentPolicy;
                long currentRevision;
                while (true)
                {
                    int remaining;
                    lock (gate)
                    {
                        if (stopped)
                            return;
                        signaled |= pending.WaitOne(0);
                        currentPolicy = policy;
                        currentRevision = revision;
                        if (currentRevision == refreshedRevision || pendingEditAt is not { } start)
                            break;
                        remaining = EditQuietMilliseconds - (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        if (remaining <= 0)
                        {
                            pendingEditAt = null;
                            break;
                        }
                    }
                    pending.WaitOne(remaining);
                    // A focus switch, policy update or shutdown interrupts the
                    // wait even when the previous host is still sending edits.
                    signaled = true;
                }

                if (currentRevision != refreshedRevision || retryCapture)
                    lastBoundsRefresh = Stopwatch.GetTimestamp();
                if (currentRevision != refreshedRevision)
                {
                    refreshedRevision = currentRevision;
                    retryCapture = false;
                    Refresh(source, currentPolicy, currentRevision, allowRetry: true);
                }
                else if (retryCapture)
                {
                    retryCapture = false;
                    Refresh(source, currentPolicy, currentRevision, allowRetry: false);
                }
                else
                    RefreshBounds(source, currentRevision, signaled, ref lastBoundsRefresh);
            }
        }
        catch (Exception error) when (IsProviderFailure(error))
        {
            lock (gate)
            {
                if (!stopped)
                {
                    ClearUnderlines();
                    ReportTarget(null, revision);
                    observe(new(revision, FocusState.Unavailable, null));
                }
            }
        }
        finally
        {
            lock (gate)
            {
                stopped = true;
                pending.Dispose();
            }
        }
    }

    private void Refresh(IFocusSource source, Policy currentPolicy, long currentRevision, bool allowRetry)
    {
        HostWindow? window = null;
        bool isNotepad = false;
        bool findingComposer = false;
        try
        {
            if (!currentPolicy.Enabled || canAccess?.Invoke(null) == false)
            {
                Reject(FocusState.Disabled);
                return;
            }

            window = source.Foreground;
            if (window is not { } host)
            {
                Reject(FocusState.Unavailable);
                return;
            }
            if (host.ProcessId == ownProcessId)
            {
                if (IsNotepadPointerHandoff(host))
                {
                    // Windows can briefly focus a TypeOn helper window before the card is shown.
                    // Keep the verified marks during that handoff without inspecting TypeOn itself.
                    retryCapture = true;
                    return;
                }
                Reject(FocusState.SelfOwned);
                return;
            }
            if (source.GetExecutableName(host.ProcessId) is not { } name)
            {
                Reject(FocusState.Unavailable);
                return;
            }
            if (currentPolicy.Exclusions.Contains(name) || canAccess?.Invoke(name) == false)
            {
                Reject(FocusState.Excluded);
                return;
            }
            if (name.Equals("WINWORD", StringComparison.OrdinalIgnoreCase))
            {
                // Word review belongs to the document-bound add-in. Never attach the desktop checker.
                Reject(FocusState.Delegated);
                return;
            }
            if (name.Equals("olk", StringComparison.OrdinalIgnoreCase))
            {
                // New Outlook needs its own compose check before any field can be read.
                Reject(FocusState.UnsupportedHost);
                return;
            }

            findingComposer = ComposerEdit.IsHost(name);
            IFocusField? field = source.FocusedField;
            if (field is null || field.ProcessId != host.ProcessId)
            {
                Reject(FocusState.Unavailable, diagnoseFields ? field is null ? "MissingFocusedField" : "FocusProcessChanged" : null);
                return;
            }
            bool? protectedField = field.IsProtected;
            if (protectedField is not false)
            {
                Reject(protectedField is true ? FocusState.Protected : FocusState.Unavailable,
                    diagnoseFields && protectedField is null ? "MissingProtectionStatus" : null);
                return;
            }
            findingComposer = false;
            string[]? documentHosts = null;
            if (IsBrowser(name) && domainExclusions?.Invoke() is { Active: true } domains)
            {
                documentHosts = source.GetBrowserDocumentHosts(host, field, name);
                if (!domains.Allows(documentHosts))
                {
                    Reject(FocusState.ExcludedDomain);
                    return;
                }
            }
            if (!BrowserFieldAllowsRead(field, host, name))
            {
                Reject(FocusState.Protected, FieldDiagnostic("UnverifiedBrowserWritingField", field));
                return;
            }
            if (field.GetIdentity(host) is not { } identity)
            {
                Reject(FocusState.NoEditableField, FieldDiagnostic("MissingFocusedIdentity", field));
                // A newly focused provider may publish its runtime ID after the
                // focus event. Retry once through the full policy and identity checks.
                retryCapture = allowRetry && IsCurrent(currentRevision) && source.Foreground == host;
                return;
            }
            nint nativeWindow = field.NativeWindow;
            isNotepad = name.Equals("notepad", StringComparison.OrdinalIgnoreCase);
            UseCurrentRevision(currentRevision, () =>
            {
                if (underlineRequest?.NotepadEditor is { } editor && (!isNotepad || editor != (identity, nativeWindow)))
                    ClearUnderlines();
            });
            int? notepadCaret = isNotepad
                ? NativeEditHost.CaptureNotepadCaret(identity, nativeWindow) : null;
            bool isOutlook = name.Equals("OUTLOOK", StringComparison.OrdinalIgnoreCase);
            bool isExcel = name.Equals("EXCEL", StringComparison.OrdinalIgnoreCase);
            bool isOneNote = name.Equals("ONENOTE", StringComparison.OrdinalIgnoreCase);
            OutlookDraft? outlook = isOutlook ? OutlookDraft.TryCapture(identity, field) : null;
            if (isOutlook && outlook is null)
            {
                Reject(FocusState.NoEditableField);
                return;
            }
            // Chrome's address bar and browser UI must never acquire the paste
            // capability. Require an actual HTTP(S) document and a multiline editor.
            bool chrome = FocusedParagraph.SupportsWebComposer(name);
            if (chrome) documentHosts ??= source.GetBrowserDocumentHosts(host, field, name);
            bool webEditor = chrome && documentHosts is { Length: > 0 };
            PreparedParagraph? composer = ComposerEdit.IsHost(name) || webEditor ? field.PrepareComposer() : null;
            PreparedParagraph? paragraph = isExcel ? field.PrepareExcelFormulaBar() :
                isOneNote ? field.PrepareOneNoteOutline() :
                outlook is null ? composer ?? field.PrepareParagraph() : outlook.Prepare(field);
            if (paragraph is null && RetryNotepadParagraph())
                return;
            if (paragraph is null && (isExcel || isOneNote || !field.SupportsBoundsOnly))
            {
                Reject(FocusState.NoEditableField, FieldDiagnostic("UnsupportedEditablePattern", field));
                return;
            }

            if (!StillFocused())
            {
                Reject(FocusState.Changed);
                return;
            }

            source.Watch(field, identity);
            if (!StillFocused())
            {
                Reject(FocusState.Changed);
                return;
            }

            bool? protectedNow = field.IsProtected;
            if (protectedNow is not false)
            {
                Reject(protectedNow is true ? FocusState.Protected : FocusState.Unavailable);
                return;
            }
            if (!IsCurrent(currentRevision))
                return;
            if (canAccess?.Invoke(name) == false)
            {
                Reject(FocusState.Excluded);
                return;
            }
            if (!BrowserFieldAllowsRead(field, host, name))
            {
                Reject(FocusState.Protected);
                return;
            }

            if (!isExcel)
                TrackTarget();
            if (paragraph is null)
            {
                Publish(new(currentRevision, FocusState.Editable, host));
                return;
            }

            if (!IsCurrent(currentRevision))
                return;
            if (canAccess?.Invoke(name) == false)
            {
                Reject(FocusState.Excluded);
                return;
            }
            if (!DocumentCurrent(source, host, field, name, documentHosts))
            {
                Reject(FocusState.ExcludedDomain);
                return;
            }
            if (!IsCurrent(currentRevision))
                return;

            reading?.Invoke(currentRevision, identity);
            string? text = paragraph.Read();
            TextExcerpt? excerpt = null;
            if (composer is not null && text is { Length: > NativeEditHost.MaxLength })
            {
                if (StillFocused() && field.IsProtected is false && canAccess?.Invoke(name) != false &&
                    composer.SelectionOffsets?.Invoke(text) is { } selection)
                    excerpt = TextExcerpt.Around(text, selection);
                if (excerpt is not null)
                    paragraph = excerpt.Bind(composer);
                text = excerpt?.Text;
            }
            if (text is null && composer is not null && StillFocused() && field.IsProtected is false &&
                canAccess?.Invoke(name) != false && field.PrepareParagraph() is { } fallback)
            {
                // A large composer can still show paragraph issues. Never map
                // partial offsets to a paste in the full document.
                composer = null;
                paragraph = fallback;
                text = paragraph.Read();
            }
            if (isExcel && !ExcelFormulaBar.IsProse(text))
            {
                Reject(FocusState.NoEditableField);
                return;
            }
            if (text is not null && canAccess?.Invoke(name) != false && StillFocused() && field.IsProtected is false &&
                BrowserFieldAllowsRead(field, host, name) &&
                (outlook is null || outlook.IsCurrent()) &&
                (notepadCaret is null || NativeEditHost.CaptureNotepadCaret(identity, nativeWindow) == notepadCaret))
            {
                if (isExcel)
                    TrackTarget();
                var snapshot = new FocusedParagraph(identity, currentRevision, text, nativeWindow, notepadCaret)
                {
                    Outlook = outlook,
                    CopyOnly = isExcel || isOneNote,
                    UsesComposerPaste = composer is not null,
                    FlowPage = webEditor && field.FlowPage,
                    VideoRightToLeft = webEditor && field.FlowPage ? field.VideoRightToLeft : null,
                    ChromeHosts = webEditor && composer is not null ? documentHosts : null,
                    Excerpt = excerpt,
                };
                (snapshot, paragraph) = NativeEditHost.CaptureParagraph(snapshot, paragraph);
                captured = (snapshot, paragraph);
                if (snapshot.Text.Length != 0 && !DraftInsertion.IsCandidate(snapshot)) browserCaret = null;
                if (showTarget is not null && (snapshot.Text.Length == 0 || DraftInsertion.IsCandidate(snapshot)) && tracked is { } blank && blank.Field == identity)
                    ReadBounds(field, blank, currentRevision);
                Publish(new(currentRevision, FocusState.Captured, host, snapshot));
                if (showSelection is not null && IsCurrent(currentRevision))
                    RefreshWritingSelection(field, identity, currentRevision, TryBounds(field));
                RefreshNotepadUnderlines(field, source, snapshot);
            }
            else if (!RetryNotepadParagraph())
                Reject(FocusState.Changed);

            bool StillFocused() => IsCurrent(currentRevision) && source.Foreground == host &&
                source.FocusedField is { } latest && latest.ProcessId == host.ProcessId &&
                latest.GetIdentity(host) == identity && DocumentCurrent(source, host, latest, name, documentHosts) &&
                IsCurrent(currentRevision);

            bool RetryNotepadParagraph()
            {
                if (!allowRetry || !isNotepad || !HasNotepadUnderlines(currentRevision, identity, nativeWindow) ||
                    source.Foreground != host || source.FocusedField is not { } latest || latest.ProcessId != host.ProcessId ||
                    latest.NativeWindow != nativeWindow || latest.GetIdentity(host) != identity || latest.IsProtected is not false ||
                    canAccess?.Invoke(name) == false)
                    return false;

                // Caret movement can invalidate the paragraph range during a read. A retry
                // for the same verified editor leaves the document underline request intact.
                retryCapture = true;
                return true;
            }

            void TrackTarget()
            {
                if (showTarget is null && showUnderlines is null && showSelection is null)
                    return;
                tracked = new(identity, name, documentHosts);
                ReadBounds(field, tracked, currentRevision);
            }
        }
        catch (Exception error) when (IsProviderFailure(error))
        {
            Reject(FocusState.Unavailable, diagnoseFields ? $"ProviderFailure:{error.HResult:X8}" : null);
        }

        string? FieldDiagnostic(string reason, IFocusField field)
        {
            if (!diagnoseFields || !IsCurrent(currentRevision))
                return null;

            try { return field.DescribeCapabilities() is { } detail ? $"{reason}\t{detail}" : reason; }
            catch (Exception error) when (IsProviderFailure(error)) { return reason; }
        }

        void Reject(FocusState reason, string? diagnostic = null)
        {
            if (!IsCurrent(currentRevision))
                return;
            if (reason is FocusState.Changed or FocusState.Unavailable && window is { } notepad &&
                source.Foreground == notepad && MayRetryNotepadPointerHandoff(notepad, currentRevision))
            {
                retryCapture = true;
                return;
            }
            // Accept or Undo can invalidate the range during a read. Once the watcher is dropped,
            // Notepad may leave the same editor focused without another event to restart capture.
            // Chromium can publish the foreground window before its focused
            // element. Retry discovery once, never a read or an edit. The next
            // pass checks foreground, policy, identity and protection afresh.
            retryCapture = allowRetry && IsCurrent(currentRevision) &&
                ((isNotepad && reason == FocusState.Changed) ||
                 (findingComposer && reason == FocusState.Unavailable && window == source.Foreground));
            captured = null;
            UseCurrentRevision(currentRevision, ClearUnderlines);
            tracked = null;
            ReportTarget(null, currentRevision);
            source.Watch(null, null);
            ReportSelection(null, currentRevision);
            Publish(new(currentRevision, reason, window) { FieldDiagnostic = diagnostic });
        }
    }

    private void RefreshBounds(IFocusSource source, long currentRevision, bool signaled, ref long lastBoundsRefresh)
    {
        if (tracked is not { } active || !IsCurrent(currentRevision) || canAccess?.Invoke(active.Executable) == false)
            return;

        try
        {
            HostWindow window = active.Field.Window;
            var foreground = source.Foreground;
            if (foreground is { } host && IsNotepadPointerHandoff(host))
                return;
            // Keep foreground and permission checks on every tick. Choose the tick
            // nearest 300 ms using elapsed time after the idle query, so a stalled
            // worker doesn't skip again as the overlay approaches its 500 ms expiry.
            if (foreground == window && !signaled && source.IsSessionIdle &&
                Stopwatch.GetElapsedTime(lastBoundsRefresh).TotalMilliseconds <
                    IdleRefreshMilliseconds - BoundsRefreshMilliseconds / 2)
                return;
            lastBoundsRefresh = Stopwatch.GetTimestamp();
            if (foreground == window && source.FocusedField is { } field &&
                field.ProcessId == window.ProcessId && field.GetIdentity(window) == active.Field && field.IsProtected is false &&
                DocumentCurrent(source, window, field, active.Executable, active.DocumentHosts) &&
                BrowserFieldAllowsRead(field, window, active.Executable) &&
                (captured?.Snapshot.Outlook is not { } outlook || outlook.IsCurrent()))
            {
                // UI Automation bounds cross the process boundary. Share one viewport
                // within this refresh only, keeping the post-measure identity checks.
                var viewport = ReadBounds(field, active, currentRevision);
                // Native controls can change selection without a UIA event. Probe
                // only geometry on the already verified, captured field. Keep
                // tracking visible arrows at the normal bounds refresh rate.
                if (showSelection is not null && captured is { } current &&
                    current.Snapshot.Revision == currentRevision && current.Snapshot.Field == active.Field &&
                    (HasReportedSelection(currentRevision) ||
                     Stopwatch.GetElapsedTime(selectionCheckedAt) >= TimeSpan.FromMilliseconds(500)))
                    RefreshWritingSelection(field, active.Field, currentRevision, viewport);
                MeasureUnderlines(field, source, active, currentRevision, viewport);
                return;
            }
        }
        catch (Exception error) when (IsProviderFailure(error)) { }

        tracked = null;
        ReportTarget(null, currentRevision);
        Invalidate(FocusChange.Focus);
    }

    private void RefreshWritingSelection(IFocusField field, FieldIdentity identity, long value, Rectangle? bounds)
    {
        if (showSelection is null || !IsCurrent(value))
            return;

        selectionCheckedAt = Stopwatch.GetTimestamp();
        WritingSelectionAnchor? anchor = null;
        try
        {
            if (bounds is { } viewport && field.WritingSelectionBounds(viewport) is { Length: > 0 } lines)
                anchor = new(identity, value, lines.Aggregate(Rectangle.Union), lines[0]);
        }
        catch (Exception error) when (IsProviderFailure(error)) { }
        ReportSelection(anchor, value);
    }

    private void ReportSelection(WritingSelectionAnchor? anchor, long value)
    {
        lock (gate)
        {
            if (stopped || revision != value || reportedSelection == anchor)
                return;
            reportedSelection = anchor;
            showSelection?.Invoke(anchor);
        }
    }

    private bool HasReportedSelection(long value)
    {
        lock (gate)
            return !stopped && revision == value && reportedSelection is not null;
    }

    private bool HasNotepadUnderlines(long value, FieldIdentity field, nint nativeWindow)
    {
        lock (gate)
            return !stopped && revision == value && underlineRequest?.NotepadEditor == (field, nativeWindow);
    }

    private bool MayRetryNotepadPointerHandoff(HostWindow window, long value)
    {
        lock (gate)
            return !stopped && revision == value && underlineRequest?.NotepadEditor is { } editor &&
                editor.Field.Window == window && IsOpeningNotepadPointerReview(editor.Field);
    }

    public void TrackUnderlines(long value, string paragraphId, UnderlineSpan[] spans, string? documentText = null, bool locateCaret = false,
        (FieldIdentity Field, nint Editor)? notepadEditor = null)
    {
        lock (gate)
        {
            if (stopped || revision != value || showUnderlines is null)
                return;
            if (spans.Length == 0)
                ClearUnderlines();
            else
            {
                underlineRequest = new(value, paragraphId, spans, documentText, locateCaret, notepadEditor);
                // Measure new engine results on the UI Automation worker immediately.
                pending.Set();
            }
        }
    }

    private void RefreshNotepadUnderlines(IFocusField field, IFocusSource source, FocusedParagraph snapshot)
    {
        UnderlineRequest? request;
        lock (gate)
            request = underlineRequest;
        if (request?.NotepadEditor is not { } editor || request.Revision != snapshot.Revision)
            return;
        if (editor != (snapshot.Field, snapshot.NativeWindow))
            UseCurrentRevision(snapshot.Revision, ClearUnderlines);
        else if (tracked is { } active && IsCurrent(snapshot.Revision))
            MeasureUnderlines(field, source, active, snapshot.Revision, TryBounds(field));
    }

    private void MeasureUnderlines(IFocusField field, IFocusSource source, TrackedField active, long value, Rectangle? viewport)
    {
        var identity = active.Field;
        UnderlineRequest? request;
        bool verifyDocument;
        lock (gate)
        {
            request = underlineRequest;
            verifyDocument = verifyRetainedNotepadText;
        }

        if (request is not { } wanted || wanted.Revision != value || wanted.ParagraphId != identity.RuntimeId ||
            captured is not { } current || current.Snapshot.Revision != value || current.Snapshot.Field != identity)
            return;

        UnderlineGeometry? geometry = null;
        try
        {
            if (IsCurrent(value) && viewport is { Width: > 0, Height: > 0 } bounds)
            {
                var prepared = wanted.DocumentText is null ? current.Source : field.PrepareDocument(NotepadDocument.MaximumLength);
                if (verifyDocument && wanted.DocumentText is { } expected)
                {
                    // A caret move can look like an edit. Keep the old paint only while
                    // the live, policy-checked document still matches.
                    string? live = prepared?.Read();
                    lock (gate)
                    {
                        if (stopped || revision != value || !ReferenceEquals(underlineRequest, wanted))
                            return;
                        if (live is not null && live != expected)
                        {
                            ClearUnderlines();
                            return;
                        }
                        verifyRetainedNotepadText = live is null;
                    }
                }
                // A verified viewport may have no visible marks while scrolling. Keep reporting its geometry.
                long measuredAt = Stopwatch.GetTimestamp();
                UnderlineRectangle[]? rectangles = prepared?.Measure?.Invoke(wanted.DocumentText ?? current.Snapshot.Text, wanted.Spans);
                if (rectangles is not null && source.Foreground == identity.Window &&
                    source.FocusedField is { } focused && focused.ProcessId == identity.Window.ProcessId &&
                    focused.GetIdentity(identity.Window) == identity && focused.IsProtected is false &&
                    BrowserFieldAllowsRead(focused, identity.Window, active.Executable) &&
                    DocumentCurrent(source, identity.Window, focused, active.Executable, active.DocumentHosts))
                {
                    int? offset = null;
                    if (wanted.LocateCaret)
                    {
                        try
                        {
                            offset = wanted.DocumentText is null ? prepared?.LocateCaret?.Invoke(current.Snapshot.Text) :
                                current.Snapshot.NotepadCaret;
                        }
                        catch (Exception error) when (IsProviderFailure(error)) { }
                    }
                    geometry = new(identity, value, bounds, rectangles, wanted.DocumentText is not null, offset,
                        current.Snapshot.NativeWindow, measuredAt);
                }
            }
        }
        catch (Exception error) when (IsProviderFailure(error)) { }
        if (geometry is null && source.Foreground is { } foreground && IsNotepadPointerHandoff(foreground))
            return;
        ReportUnderlines(geometry, value, wanted);
    }

    private void ReportUnderlines(UnderlineGeometry? geometry, long value, UnderlineRequest? expected = null)
    {
        lock (gate)
        {
            if (!stopped && revision == value && underlineRequest is not null &&
                (expected is null || ReferenceEquals(expected, underlineRequest)))
                showUnderlines?.Invoke(geometry);
        }
    }

    private void ClearUnderlines()
    {
        notepadPointerOpening = null;
        verifyRetainedNotepadText = false;
        if (underlineRequest is null)
            return;
        underlineRequest = null;
        showUnderlines?.Invoke(null);
    }

    private static Rectangle? TryBounds(IFocusField field)
    {
        try { return field.Bounds; }
        catch (Exception error) when (IsProviderFailure(error)) { return null; }
    }

    private Rectangle? ReadBounds(IFocusField field, TrackedField active, long currentRevision)
    {
        var bounds = TryBounds(field);
        Rectangle? caret = null;
        bool queriedCaret = false;
        if (showTarget is not null && bounds is { Width: > 0, Height: > 0 } viewport && captured is { } current &&
            current.Snapshot.Revision == currentRevision && current.Snapshot.Field == active.Field &&
            (current.Snapshot.Text.Length == 0 || DraftInsertion.IsCandidate(current.Snapshot)))
        {
            queriedCaret = true;
            try { caret = field.WritingCaret(active.Field.Window, viewport); }
            catch (Exception error) when (IsProviderFailure(error)) { }
        }
        // Chromium can leave OBJID_CARET at the old absolute position as a
        // centered, empty editor moves. Keep the original inset until the
        // provider reports a fresh caret. Never infer a new insertion range.
        if (caret is { } raw && bounds is { } box && IsBrowser(active.Executable))
        {
            // Closing the writer recaptures the editor. Reuse only visual
            // geometry for the same unchanged field and still-stale caret.
            // A new revision must independently verify that it is blank.
            if (browserCaret is { } last && last.Field == active.Field && last.Raw == raw &&
                (last.Revision == currentRevision || (last.Bounds == box &&
                    Stopwatch.GetElapsedTime(last.Time) < TimeSpan.FromSeconds(30))) &&
                Math.Abs(last.Bounds.Width - box.Width) <= 1 &&
                Math.Abs(last.Bounds.Height - box.Height) <= 1)
            {
                var point = last.Displayed;
                point.Offset(box.Left - last.Bounds.Left, box.Top - last.Bounds.Top);
                if (box.Contains(point.Left, point.Top + point.Height / 2)) caret = point;
            }
            browserCaret = (currentRevision, active.Field, box, raw, caret.Value, Stopwatch.GetTimestamp());
        }
        else if (queriedCaret || browserCaret?.Field != active.Field) browserCaret = null;

        ReportTarget(bounds is { Width: > 0, Height: > 0 } rect ?
            new FocusedTarget(active.Field, active.Executable, rect, active.DocumentHosts) { Caret = caret } : null,
            currentRevision);
        return bounds;
    }

    public static bool IsBrowser(string name) => name.Equals("chrome", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("msedge", StringComparison.OrdinalIgnoreCase) || name.Equals("firefox", StringComparison.OrdinalIgnoreCase);

    internal static bool BrowserFieldAllowsRead(IFocusField field, HostWindow host, string executable) =>
        !IsBrowser(executable) || field.AllowsBrowserCapture(host, executable);

    private bool DocumentCurrent(IFocusSource source, HostWindow host, IFocusField field, string executable, string[]? capturedHosts)
    {
        if (!IsBrowser(executable) || domainExclusions?.Invoke() is not { Active: true } domains)
            return true;
        if (!domains.Allows(capturedHosts))
            return false;
        return source.GetBrowserDocumentHosts(host, field, executable) is { } fresh &&
            domains.Allows(fresh) && fresh.SequenceEqual(capturedHosts!);
    }

    private void ReportTarget(FocusedTarget? target, long currentRevision)
    {
        lock (gate)
        {
            if (stopped || revision != currentRevision || reportedTarget == target)
                return;

            reportedTarget = target;
            showTarget?.Invoke(target);
        }
    }

    public bool IsCurrent(long value)
    {
        lock (gate)
            return !stopped && revision == value;
    }

    public Task<RewriteSelection?> CaptureSelectionAsync(FocusedParagraph snapshot, Func<bool> permitted,
        CancellationToken cancellation) => CaptureSelectionAsync(snapshot.Revision, permitted, cancellation,
            () => RewriteSelection.CaptureWritingSelection(snapshot));

    public Task<RewriteSelection?> CaptureChatAsync(FocusedParagraph snapshot, Func<bool> permitted,
        out long requestRevision)
    {
        return CaptureChatAsync(snapshot.Revision, permitted,
            () => RewriteSelection.CaptureWritingSelection(snapshot),
            allowCopy => RewriteSelection.Capture(snapshot, allowCopyOnly: allowCopy), out requestRevision);
    }

    internal Task<RewriteSelection?> CaptureChatAsync(long value, Func<bool> permitted,
        Func<RewriteSelection?> selection, Func<bool, RewriteSelection?> passage, out long requestRevision)
    {
        // Bind the request before queueing so an edit while the worker is
        // waiting cannot be mistaken for focus returning from a review card.
        lock (gate)
        {
            requestRevision = revision;
            if (stopped || !policy.Enabled) return Task.FromResult<RewriteSelection?>(null);
        }
        long before = requestRevision;
        return Task.Run(() =>
        {
            try
            {
                bool Valid() => permitted() && IsCurrent(before);
                if (!Valid()) return null;
                // Only the native route revalidates the exact text when focus
                // returned from a review card with a newer revision.
                bool current = before == value;
                var result = current ? selection() : null;
                if (result is null && Valid()) result = passage(current);
                return Valid() ? result : null;
            }
            catch (Exception error) when (IsProviderFailure(error)) { return null; }
        });
    }

    public async Task<RewriteSelection?> CaptureRewriteAsync(FocusedParagraph snapshot, bool improve,
        bool allowMultiline, Func<bool> permitted)
    {
        // Opening the launcher can itself change the focus revision. Native
        // hosts revalidate the field and text after focus returns. Only the
        // copy-only fallback requires the original monitor revision too.
        var native = await Task.Run(() =>
        {
            try
            {
                if (!permitted()) return null;
                return improve ? RewriteSelection.CaptureReviewedParagraph(snapshot) :
                    NativeEditHost.WaitForEditorFocus(snapshot) && permitted()
                        ? RewriteSelection.Capture(snapshot, allowCopyOnly: false) : null;
            }
            catch (Exception error) when (IsProviderFailure(error)) { return null; }
        }).ConfigureAwait(false);
        if (!permitted()) return null;
        if (improve || native is not null) return native;
        return await CaptureSelectionAsync(snapshot.Revision, permitted, CancellationToken.None,
            () => RewriteSelection.Capture(snapshot, allowCopyOnly: true, allowMultiline)).ConfigureAwait(false);
    }

    // Never hold the monitor lock during a cross-process provider call. A
    // focus change must be able to invalidate the result while the call runs.
    internal Task<RewriteSelection?> CaptureSelectionAsync(long value, Func<bool> permitted,
        CancellationToken cancellation, Func<RewriteSelection?> read) => Task.Run(() =>
    {
        bool Current() => !cancellation.IsCancellationRequested && IsCurrent(value) && permitted();
        try
        {
            if (!Current()) return null;
            var result = read();
            return Current() ? result : null;
        }
        catch (Exception error) when (IsProviderFailure(error)) { return null; }
    });

    public void UseCurrentRevision(long value, Action use)
    {
        lock (gate)
        {
            if (!stopped && revision == value)
                use();
        }
    }

    private void Publish(FocusObservation observation)
    {
        lock (gate)
        {
            if (!stopped && revision == observation.Revision)
                observe(observation);
        }
    }

    internal static bool IsProviderFailure(Exception error) => OutlookDraft.IsProviderFailure(error) ||
        error is Win32Exception or InvalidOperationException or UnauthorizedAccessException or ArgumentException;

    public void Dispose()
    {
        lock (gate)
        {
            if (stopped)
                return;
            stopped = true;
            pending.Set();
        }
    }

    private sealed record Policy(bool Enabled, HashSet<string> Exclusions);
    private sealed record TrackedField(FieldIdentity Field, string Executable, string[]? DocumentHosts);
}

internal interface IFocusSource : IDisposable
{
    bool IsSessionIdle => false;
    HostWindow? Foreground { get; }
    string? GetExecutableName(int processId);
    IFocusField? FocusedField { get; }
    string[]? GetBrowserDocumentHosts(HostWindow window, IFocusField field, string executable) => null;
    void Watch(IFocusField? field, FieldIdentity? identity);
}

internal interface IFocusField
{
    bool FlowPage => false;
    bool? VideoRightToLeft => null;
    nint NativeWindow => 0;
    OutlookFieldKind? OutlookKind => null;
    string? ReadOutlookSubject() => null;
    int ProcessId { get; }
    bool? IsProtected { get; }
    bool AllowsBrowserCapture(HostWindow host, string executable) => false;
    Rectangle? Bounds { get; }
    bool SupportsBoundsOnly { get; }
    FieldIdentity? GetIdentity(HostWindow host);
    PreparedParagraph? PrepareParagraph();
    PreparedParagraph? PrepareComposer() => null;
    PreparedParagraph? PrepareDocument(int limit) => null;
    string? DescribeCapabilities() => null;
    string? ReadWritingSelection(int limit) => null;
    Rectangle? WritingCaret(HostWindow host, Rectangle viewport) => null;
    Rectangle[] WritingSelectionBounds(Rectangle viewport) => [];
    PreparedParagraph? PrepareExcelFormulaBar() => null;
    PreparedParagraph? PrepareOneNoteOutline() => null;
}
