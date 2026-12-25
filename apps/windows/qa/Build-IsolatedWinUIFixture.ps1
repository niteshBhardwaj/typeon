param([Parameter(Mandatory)][string]$OutputDirectory, [Parameter(Mandatory)][ValidateSet('Labels','WriterReflow','TrayOutage','ReducedMotion','HighContrast','Chat','Guided','GuidedLarge','Correction','SharedSnippets','RestrictedChat','CustomSelection','SlowTheme','Writing','InlineCopy','DetachedAgent')][string]$Scenario,
    [switch]$CompactWriter)
if ($CompactWriter -and $Scenario -ne 'Writing') { throw 'CompactWriter requires the isolated Writing scenario.' }

# Build a disposable WinUI test fixture. Do not install or ship its output.
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'Use-DesktopRuntime.ps1')
$code = (Resolve-Path (Join-Path $PSScriptRoot '../WritingAssistant')).Path
$src = Join-Path $code 'bin/Release/net10.0-windows10.0.19041.0/win-x64'
$folder = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$null = New-Item -ItemType Directory -Path "$folder/bin","$folder/obj/ref"

# WinUI resolves project references in the redirected output during XAML compilation.
foreach ($file in 'TypeOn.Preferences.dll','WritingAssistant.Badge.dll','WritingAssistant.Engine.dll','WritingAssistant.Focus.dll','writing_engine.dll') {
    Copy-Item -LiteralPath "$src/$file" -Destination "$folder/bin"
    Copy-Item -LiteralPath "$src/$file" -Destination "$folder/obj/ref"
}

if ($Scenario -eq 'DetachedAgent') {
    # Exercise the real window without a workspace, tray, global hooks or network.
    $replace = 'App.xaml.cs'
    $source = [IO.File]::ReadAllText("$code/$replace")
    $marker = '            window = new MainWindow(profile, excludedApps, trace,'
    if (!$source.Contains($marker)) { throw 'App startup changed.' }
    $fixture = @'
            if (arguments.Contains("--qa-draft-only") &&
                Enum.TryParse<Engine.WritingAgent>(Environment.GetEnvironmentVariable("TYPEON_QA_AGENT"), out var agent))
            {
                WorkspaceVoice? voice = null;
                var race = Environment.GetEnvironmentVariable("TYPEON_QA_VOICE_RACE");
                if (race is "Preview" or "Accept")
                {
                    var selected = new TypeOn.Inference.VoiceSelection(Guid.NewGuid(), TypeOn.Inference.VoiceAudience.Message);
                    var gate = Environment.GetEnvironmentVariable("TYPEON_QA_VOICE_GATE")!;
                    async Task DelayedReply(CancellationToken token)
                    {
                        // Wait for the newer preview, ignoring cancellation until released.
                        for (int i = 0; i < 400 && !File.Exists(gate); i++) await Task.Delay(50);
                        File.WriteAllText(gate + ".result", token.IsCancellationRequested ? "cancelled" : "active");
                    }
                    int validations = 0;
                    voice = new WorkspaceVoice(async (text, _, _, token) =>
                    {
                        if (text.StartsWith("Second", StringComparison.Ordinal))
                        {
                            if (race == "Preview") await DelayedReply(token);
                            return new(["Second revised note."], Voice: selected);
                        }
                        return new(["First revised note."], Voice: selected);
                    }, async (_, token) =>
                    {
                        if (race == "Accept" && ++validations == 1) await DelayedReply(token);
                        return true;
                    });
                }
                var tool = new WritingAgentWindow(agent, () => true, voice);
                tool.Closed += (_, _) => ReleaseInstance();
                tool.Activate();
                return;
            }
'@
    [IO.File]::WriteAllText("$folder/$replace", $source.Replace($marker, $fixture + "`r`n" + $marker))
    $agentSource = [IO.File]::ReadAllText("$code/WritingAgentWindow.cs")
    $marker = '        editor.Header = caption;'
    if (!$agentSource.Contains($marker)) { throw 'Agent editor changed.' }
    $seed = @'
        editor.Document.SetText(TextSetOptions.None, agent == WritingAgent.Resume
            ? "Role: First\rEmployer: Acme\r\rRole: Second\rEmployer: North"
            : "First \U0001f4cc note.\rSecond note prior to noon.");
        editor.Document.Selection.SetRange(0, 0);
'@
    $agentSource = $agentSource.Replace('options.SelectedIndex = 0;', 'options.SelectedIndex = voice is null ? 0 : 2;')
    [IO.File]::WriteAllText("$folder/WritingAgentWindow.cs", $agentSource.Replace($marker, $marker + "`r`n" + $seed))
    $replace += ';WritingAgentWindow.cs'
} elseif ($Scenario -eq 'InlineCopy') {
    $replace = 'WritingClipboard.cs'
    @'
namespace WritingAssistant;
internal static class WritingClipboard
{
    public static bool TryCopy(string text, bool privateContent = false)
    {
        if (text != "beautifully" || !privateContent) return false;
        var marker = System.IO.Path.Combine(AppContext.BaseDirectory, "fixture-copy-only.txt");
        System.IO.File.AppendAllText(marker, "1");
        return System.IO.File.ReadAllText(marker) == "11";
    }
}
'@ | Set-Content -LiteralPath "$folder/$replace" -Encoding utf8
} elseif ($Scenario -eq 'Writing') {
    $replace = 'MainWindow.Write.cs'
    $source = [IO.File]::ReadAllText("$code/$replace")
    $marker = 'var providers = new List<DraftProvider>();'
    if (!$source.Contains($marker)) { throw 'Missing draft provider list.' }
    $fixture = @'
        if (draftOnlyForQa || testEditorOnly)
        {
            providers.Add(new("Offline writing fixture", async (request, token) =>
            {
                if (!request.IsValid()) throw new InvalidOperationException();
                foreach (var failure in new[] { "timeout", "rate_limited", "chatgpt_sign_in", "sensitive_passage" })
                    if (request.Instruction.EndsWith(failure)) return new(null, failure, failure == "rate_limited" ? TimeSpan.FromSeconds(42) : null);
                if (request.Instruction.EndsWith("stale_result"))
                    return new(new(1, request.ContextId, Guid.NewGuid(), request.Revision, ["Discard this."]), null);
                if (request.Instruction.EndsWith("delay")) await Task.Delay(1500);
                if (request.Instruction.EndsWith("rapid interruption", StringComparison.Ordinal))
                {
                    var before = GetInferencePolicy();
                    var dispatcher = DispatcherQueue;
                    if (!dispatcher.HasThreadAccess || !before.IsCurrent()) throw new InvalidOperationException();
                    // Deliver both transitions before WinUI can run queued cleanup.
                    OnSessionChange(dispatcher, Microsoft.Win32.SessionSwitchReason.SessionLock);
                    OnSessionChange(dispatcher, Microsoft.Win32.SessionSwitchReason.SessionUnlock);
                    var during = GetInferencePolicy();
                    if (SessionSuspended && !before.IsCurrent() && !during.IsCurrent())
                        trace?.Policy("FixtureRapidResumeBlocked");
                    await Task.Delay(250);
                    if (token.IsCancellationRequested && draftWindow is null && !before.IsCurrent() &&
                        !during.IsCurrent() && GetInferencePolicy().IsCurrent())
                        trace?.Policy("FixtureLateSessionReply");
                }
                if (request.Instruction.EndsWith("session interruption", StringComparison.Ordinal))
                {
                    var dispatcher = DispatcherQueue;
                    await Task.Run(() =>
                    {
                        OnSessionChange(dispatcher, Microsoft.Win32.SessionSwitchReason.SessionLock);
                        OnSessionChange(dispatcher, Microsoft.Win32.SessionSwitchReason.RemoteDisconnect);
                        OnSessionChange(dispatcher, Microsoft.Win32.SessionSwitchReason.RemoteConnect);
                    });
                    await Task.Delay(250);
                    if (SessionSuspended && token.IsCancellationRequested && draftWindow is null)
                        trace?.Policy("FixtureLockedAfterReconnect");
                    OnSessionChange(dispatcher, Microsoft.Win32.SessionSwitchReason.SessionUnlock);
                    await Task.Delay(250);
                    trace?.Policy("FixtureLateSessionReply");
                }
                if (request.Instruction.EndsWith("destination race", StringComparison.Ordinal))
                {
                    trace?.Policy("FixtureWaitingForDestinationChange");
                    try { await Task.Delay(6000, token); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        // Deliberately deliver a valid response after cancellation.
                        await Task.Delay(100);
                        trace?.Policy("FixtureReturningAfterCancellation");
                    }
                }
                if (request.Instruction.StartsWith("Suggest three distinct writing starters for Video prompt.", StringComparison.Ordinal))
                {
                    // A provider can echo the built-in label and seed exactly.
                    var first = DraftWriting.VideoStarters()[0];
                    var payload = System.Text.Json.JsonSerializer.Serialize(new { version = 1, ideas = new[] {
                        new { label = first.Label, seed = first.Seed },
                        new { label = "Plan a scene", seed = "Film [subject] in [location] at [time]." }
                    }});
                    return new(new(1, request.ContextId, request.RequestId, request.Revision, [payload]), null);
                }
                string text = request.Instruction.Contains("Suggest three distinct")
                    ? """{"version":1,"ideas":[{"label":"Create a brief","seed":"Prepare a brief for [audience]."}]}"""
                    : request.Operation == "rewrite" && request.Instruction.Contains("warmer") && request.Passage == "My edited text."
                        ? "Enjoy the book!" : request.Operation == "rewrite" ? "Keep reading." : "Open the book and keep reading.";
                return new(new(1, request.ContextId, request.RequestId, request.Revision, [text]), null);
            }));
            var standard = providers[0];
            int videoRequests = 0;
            providers[0] = standard with { Stream = async (input, cancel, emit) =>
            {
                const string reference = "a bronze kite over a salt lake";
                const string firstDraft = "A bronze kite dips over a salt lake at sunset.";
                const string edited = "A bronze kite dips over a salt lake at dawn.";
                if (input.Instruction.StartsWith("Write one ready-to-use video prompt.", StringComparison.Ordinal) &&
                    (input.Instruction.EndsWith(DraftWriting.VideoStarters()[1].Seed.Replace("[your reference or idea]", reference), StringComparison.Ordinal) ||
                     input.Instruction.EndsWith("Make it a silent tracking shot.", StringComparison.Ordinal)))
                {
                    bool revision = input.Operation == "rewrite";
                    if (input.Passage != (revision ? edited : "") ||
                        revision != input.Instruction.EndsWith("Make it a silent tracking shot.", StringComparison.Ordinal))
                        return new(null, "unexpected_video_request");
                    var text = revision ? "Silently track a bronze kite over a salt lake at dawn." : firstDraft;
                    if (!revision && Environment.GetEnvironmentVariable("TYPEON_QA_SLOW_FIRST") == "1")
                        await Task.Delay(4800, cancel);
                    emit(text);
                    await Task.Delay(180, cancel);
                    return new(new(1, input.ContextId, input.RequestId, input.Revision, [text]), null);
                }
                if (!input.Instruction.EndsWith(DraftWriting.VideoStarters()[0].Seed, StringComparison.Ordinal))
                    return await standard.Send(input, cancel);
                var sample = DraftWriting.VideoExample;
                if (++videoRequests == 1)
                {
                    for (int i = 0; i < 8; i++)
                    {
                        emit(sample + "\n");
                        await Task.Delay(60, cancel);
                    }
                    // Deliberately race a late reply against the retry.
                    trace?.Policy("FixtureVideoReplyPending");
                    await Task.Delay(1200);
                    emit("Stale partial");
                    if (cancel.IsCancellationRequested) trace?.Policy("FixtureVideoReplyAfterStop");
                    return new(new(1, input.ContextId, input.RequestId, input.Revision, ["Stale video"]), null);
                }
                foreach (var word in sample.Split(' '))
                {
                    await Task.Delay(45, cancel);
                    emit(word + " ");
                }
                return new(new(1, input.ContextId, input.RequestId, input.Revision, [sample]), null);
            }};
            return providers;
        }
'@
    [IO.File]::WriteAllText("$folder/$replace", $source.Replace($marker, $marker + [Environment]::NewLine + $fixture))
    # Only the isolated writer can simulate a pending composition. Exercise
    # real routed shortcuts without requiring a particular system keyboard.
    $draft = [IO.File]::ReadAllText("$code/DraftWindow.cs")
    if ($CompactWriter) {
        $placement = 'StartInline(anchor, display.WorkingArea, scale, editorBounds)'
        if (!$draft.Contains($placement)) { throw 'Missing inline placement hook.' }
        $draft = $draft.Replace($placement, 'StartInline(anchor, new Rectangle(display.WorkingArea.Location, new System.Drawing.Size(1024, 576)), scale, editorBounds)')
    }
    $hook = 'layout.PreviewKeyDown += OnKey;'
    if (!$draft.Contains($hook)) { throw 'Missing writer key handling.' }
    $composition = @'
        layout.PreviewKeyDown += (_, key) =>
        {
            if (key.Key == Windows.System.VirtualKey.F8) composing = prompt;
            else if (key.Key == Windows.System.VirtualKey.F9) EndComposition(prompt);
            else return;
            AutomationProperties.SetItemStatus(prompt, composing is null ? "Ended" : "Composing");
            key.Handled = true;
        };
'@
    [IO.File]::WriteAllText("$folder/DraftWindow.cs", $draft.Replace($hook, $composition + [Environment]::NewLine + $hook))
    $replace += ';DraftWindow.cs'
} elseif ($Scenario -eq 'SlowTheme') {
    $replace = 'MainWindow.Appearance.cs'
    $source = [IO.File]::ReadAllText("$code/$replace")
    $save = 'value => PreferenceFiles.Save(setting.Path, value)'
    if (!$source.Contains($save)) { throw 'Missing theme persistence callback.' }
    $delayed = @'
value =>
            {
                if (Environment.GetCommandLineArgs().Contains("--qa-draft-only"))
                {
                    File.WriteAllText(setting.Path + ".entered", "waiting");
                    if (!SpinWait.SpinUntil(() => File.Exists(setting.Path + ".release"), TimeSpan.FromSeconds(25)))
                        throw new IOException("Timed out waiting for theme test.");
                }
                PreferenceFiles.Save(setting.Path, value);
            }
'@
    [IO.File]::WriteAllText("$folder/$replace", $source.Replace($save, $delayed))
} elseif ($Scenario -eq 'CustomSelection') {
    $replace = 'MainWindow.SelectionTools.cs'
    $source = [IO.File]::ReadAllText("$code/$replace")
    $start = $source.IndexOf('if (clientId is not null)', $source.IndexOf('async Task<WritingPreview> Generate'))
    $end = $source.IndexOf('return WritingPreview.Failed("chatgpt_sign_in");', $start)
    if ($start -lt 0 -or $end -le $start) { throw 'Missing custom preview fixture boundaries.' }
    $local = @'
            if (action == SelectionAction.Rephrase && source.Passage == "A sunny day in a quiet park.")
            {
                if (options.SourceLocale is null) return WritingPreview.Failed("source_uncertain");
                if (options.SourceLocale != "en-US") return WritingPreview.Failed("invalid_request");
                const string revised = "A quiet park on a sunny day.";
                return new([new(1, source.Passage, "en-US", [revised])], revised) { Model = "Local language fixture" };
            }
            if (action == SelectionAction.Custom && options.Style == RewriteStyle.Custom &&
                source.Passage == "I am try to fix teh app in order to go.")
            {
                bool slow = options.Instruction == "Delayed request.";
                if (!slow && options.Instruction != "Use short sentences.")
                    return WritingPreview.Failed("invalid_request");
                if (slow && Environment.GetEnvironmentVariable("TYPEON_QA_SLOW_SELECTION") == "1")
                    await Task.Delay(4200, token);
                reportDraft?.Invoke("I am trying");
                if (slow && Environment.GetEnvironmentVariable("TYPEON_QA_STALLED_SELECTION") == "1")
                {
                    await Task.Delay(5200, token);
                    reportDraft?.Invoke("I am trying to fix");
                }
                // Simulate a provider that does not stop delivery after cancellation.
                await Task.Delay(slow ? 2200 : 200);
                reportDraft?.Invoke(slow ? "Late text" : "I am trying to fix");
                string result = slow ? "Late reply." : "I am trying to fix the app to go.";
                return new([new(1, source.Passage, prefs.Locale, [result])], result) { Model = "Local custom fixture" };
            }
'@
    $source = $source.Substring(0,$start) + $local + [Environment]::NewLine + $source.Substring($end)
    $source = $source.Replace('new(source, clientId is not null, Permitted, Generate,', 'new(source, true, Permitted, Generate,')
    $source = $source.Replace('var choices = initialId is null ? Array.Empty<AiChoice>() : AiChoices();',
        'var choices = source.Passage == "Deliver 12 units before Friday." ? new AiChoice[] { new("first", "First test model", null, null), new("second", "Second test model", null, null) } : Array.Empty<AiChoice>();')
    $source = $source.Replace('async Task<WritingPreview> Generate(', 'int improveRetries = 0; async Task<WritingPreview> Generate(')
    $batch = @'
            if (source.Passage == "We need to make a decision about the launch date by Friday so we can let the team know.")
            {
                if (action == SelectionAction.Improve && options.Retry && ++improveRetries == 1)
                    return WritingPreview.Failed("timeout");
                if (action == SelectionAction.Rephrase && options.Retry)
                {
                    reportDraft?.Invoke("Partial retry text");
                    await Task.Delay(2200, CancellationToken.None);
                    return new WritingPreview([], "Obsolete retry text.") { Model = "Late result" };
                }
                if (action == SelectionAction.Improve)
                    return new WritingPreview([], options.Retry
                        ? "We need to set a launch date by Friday so we can inform the team."
                        : "We need to choose a launch date by Friday so we can update the team.") { Model = "Local preview" };
                if (action == SelectionAction.Rephrase)
                    return new WritingPreview([], "Let\u2019s pick a launch date by Friday so we can update the team.")
                    {
                        AlternateSelection = "To keep the team informed, we need to set a launch date by Friday.",
                        Model = "Local preview"
                    };
            }
            if (action == SelectionAction.Translate && source.Passage == "Deliver 12 units before Friday." &&
                options.TargetLocale == "ko")
            {
                const string translation = "\uAE08\uC694\uC77C \uC804\uAE4C\uC9C0 12\uAC1C\uB97C \uBC30\uC1A1\uD574 \uC8FC\uC138\uC694.";
                reportDraft?.Invoke(translation[..4]);
                await Task.Delay(400, token);
                return new WritingPreview([], translation) { Model = "Local translation fixture" };
            }
            if (source.Passage == "Deliver 12 units before Friday." && reportDraft is not null &&
                (options.Tone == TonePreset.Friendly || options.Style == RewriteStyle.Shorter))
            {
                reportDraft("Deliver 12");
                await Task.Delay(1800, token);
                string text = options.Tone == TonePreset.Friendly ? "Please deliver 12 units before Friday." : "Deliver 12 before Friday.";
                return new([new(1, source.Passage, "en-US", [text])], text) { Model = choice?.Label };
            }
'@
    $ask = @'
            if (action == SelectionAction.Ask)
            {
                if (options.Instruction == "Delayed question")
                {
                    await Task.Delay(1800, CancellationToken.None);
                    return new WritingPreview([], "Obsolete answer.") { Model = "Late answer fixture" };
                }
                if (source.Passage != "Deliver 12 units before Friday." || options.Instruction != "How many units?")
                    return WritingPreview.Failed("invalid_request");
                return new WritingPreview([], "12 units.") { Model = "Local answer fixture" };
            }
            if (options.Tone == TonePreset.Direct && source.Passage == "Deliver 12 units before Friday.")
                return new WritingPreview([], "Deliver 12 units before Friday, please.") { Model = choice?.Label };
'@
    $source = $source.Replace('if (action == SelectionAction.Ask)', $ask + [Environment]::NewLine + 'if (action == SelectionAction.Ask)')
    $source = $source.Replace('if (clientId is null && LocalWriting.Supports(action))',
        $batch + [Environment]::NewLine + 'if (clientId is null && LocalWriting.Supports(action))')
    if ($source.Contains('chatGpt.PreviewSelection(') -or !$source.Contains('new(source, true, Permitted, Generate,')) {
        throw 'Unexpected selection provider in custom fixture.'
    }
    [IO.File]::WriteAllText("$folder/$replace", $source)

    # Test the actual Copy handler without accessing the Windows clipboard.
    # The unique control ID is present only when the sink was replaced.
    $card = [IO.File]::ReadAllText("$code/SelectionToolsWindow.cs")
    $sink = 'WritingClipboard.TryCopy(text, privateContent: awaitingManualCheck)'
    $copyButton = 'copy = MakeButton("Copy", CopyPreview);'
    if (!$card.Contains($sink) -or !$card.Contains($copyButton)) { throw 'Selection copy boundary changed.' }
    $card = $card.Replace($sink, 'text == "To keep the team informed, we need to set a launch date by Friday."')
    if ($card.Contains('WritingClipboard.')) { throw 'Unexpected clipboard call in selection fixture.' }
    $card = $card.Replace($copyButton, $copyButton + ' AutomationProperties.SetAutomationId(copy, "FixtureSelectionCopy");')
    [IO.File]::WriteAllText("$folder/SelectionToolsWindow.cs", $card)
    $replace += ';SelectionToolsWindow.cs'
} elseif ($Scenario -eq 'RestrictedChat') {
    $replace = 'ChatWindow.cs'
    $source = [IO.File]::ReadAllText("$code/$replace")
    $local = @'
    private int checks;
    private int sends;
    private async Task<InferenceCapabilities?> LocalAccess()
    {
        await Task.Delay(60);
        int step = ++checks;
        if (step == 4) offered = new("Local sample", "Private fixture passage", 1);
        return new("fixture", step != 3, step is not (2 or 3 or 5));
    }

    private Task<InferenceAttempt> LocalReply(InferenceRequest request)
    {
        if (++sends > 1 || request.Passage.Length != 0 || request.Instruction != "Plain message")
            throw new InvalidOperationException("Unexpected local send.");
        return Task.FromResult(new InferenceAttempt(new(request.SchemaVersion, request.ContextId,
            request.RequestId, request.Revision, ["Local answer"]), null));
    }

'@
    $source = $source.Replace('private async Task CheckAccess()', $local + '    private async Task CheckAccess()').Replace(
        'this.passageShortcut = passageShortcut;', 'this.passageShortcut = passageShortcut; this.account = new("https://localhost/", "fixture"); this.plan = null; this.contextAllowed = () => true; this.readKey = _ => ""; AutomationProperties.SetItemStatus(prompt, "Local policy fixture");').Replace(
        'client.ChatAccess(account, readKey(account), lifetime.Token)', 'LocalAccess()').Replace(
        'client.ChatAccess(account, key, turn.Token)', 'LocalAccess()').Replace('client.Preview(account, key, input, token)', 'LocalReply(input)')
    if ($source.Contains('client.ChatAccess(') -or $source.Contains('client.Preview(') -or !$source.Contains('Local policy fixture')) {
        throw 'Unexpected Chat policy fixture boundaries.'
    }
    [IO.File]::WriteAllText("$folder/$replace", $source)
} elseif ($Scenario -eq 'SharedSnippets') {
    $replace = 'SnippetWindow.cs'
    $source = [IO.File]::ReadAllText("$code/$replace")
    $local = @'
    private Snippet shared = new(Guid.NewGuid(), "Greeting", "hello", "Initial text", 1);
    private bool offline;
    private bool revoked;
    private int readsBeforeRevocation = -1;

    private async Task<SnippetCatalog> LocalRead()
    {
        await Task.Delay(60);
        if (offline)
        {
            offline = false;
            throw new HttpRequestException("Simulated temporary outage");
        }
        if (readsBeforeRevocation-- == 0) revoked = true;
        return new("fixture", [new("Local team", !revoked, [shared])]);
    }

    private async Task LocalSave(Snippet draft)
    {
        await Task.Delay(60);
        if (draft.Template == "Revoke on copy")
        {
            shared = shared with { Version = shared.Version + 1 };
            readsBeforeRevocation = 1;
            throw new HttpRequestException("Simulated conflict", null, System.Net.HttpStatusCode.Conflict);
        }
        if (draft.Template == "Conflicting text")
        {
            shared = shared with { Template = "New team text", Version = 2 };
            throw new HttpRequestException("Simulated conflict", null, System.Net.HttpStatusCode.Conflict);
        }
        if (draft.Template == "Disconnected")
        {
            offline = true;
            throw new HttpRequestException("Simulated outage");
        }
        if (draft.Template == "Revoke")
        {
            revoked = true;
            throw new HttpRequestException("Simulated permission change", null, System.Net.HttpStatusCode.Forbidden);
        }
        if (draft.Id != shared.Id || draft.Version != shared.Version) throw new InvalidDataException("Incorrect version");
        shared = draft with { Version = draft.Version + 1 };
    }

'@
    $source = $source.Replace('this.account = account;', 'this.account = account = new PreferenceAccount("https://localhost/", "fixture");')
    $source = $source.Replace('library.ReadShared(account, readKey(account), lifetime.Token)', 'LocalRead()').Replace(
        'library.Publish(account, readKey(account), group, draft, lifetime.Token)', 'LocalSave(draft)').Replace(
        'private async Task Save()', $local + '    private async Task Save()').Replace('refreshTimer.Start();', '')
    if ($source.Contains('library.Publish(') -or $source.Contains('library.ReadShared(') -or !$source.Contains('private async Task LocalSave')) {
        throw 'Unexpected shared snippet fixture boundaries.'
    }
    [IO.File]::WriteAllText("$folder/$replace", $source)
} elseif ($Scenario -eq 'Correction') {
    $replace = 'MainWindow.Inference.cs'
    $source = [IO.File]::ReadAllText("$code/$replace")
    $start = $source.IndexOf('var preview = chatGptId is not null')
    $end = $source.IndexOf('if (!Current())', $start)
    if ($start -lt 0 -or $end -le $start) { throw 'Missing preview fixture boundaries.' }
    $local = @'
            await Task.Delay(100, run.Token);
            var preview = new SamplePreview(new InferenceAttempt(
                new(1, Guid.NewGuid(), Guid.NewGuid(), request.Revision, ["We were ready.", "We are ready."]),
                null, PassageRedacted: request.Text.StartsWith("Masked")), null);
'@
    $source = $source.Substring(0, $start) + $local + [Environment]::NewLine + $source.Substring($end)
    $source = $source.Replace('profiles?.Active is null || !hasDraft', '!hasDraft').Replace(
        'sampleReady && profiles?.Active is not null;', 'sampleReady; PreviewInference.Content = "Local correction fixture"; OnlineOptions.IsExpanded = true;').Replace(
        '!PreviewInference.IsEnabled || account is null', '!PreviewInference.IsEnabled')
    [IO.File]::WriteAllText("$folder/$replace", $source)
} elseif ($Scenario -in 'Guided','GuidedLarge') {
    $replace = 'MainWindow.GuidedWriting.cs'
    $source = [IO.File]::ReadAllText("$code/$replace")
    $start = $source.IndexOf('string? planId = ChatGptForChat;')
    $end = $source.IndexOf('guidedWriting = window;')
    if ($start -lt 0 -or $end -le $start) { throw 'Missing guided writing fixture boundaries.' }
    $local = @'
        bool current = true;
        guidedWriting?.Close();
        var window = new GuidedWritingWindow(recipe, null, () => current, async (text, instruction, token) =>
        {
            // Deliberately complete stale requests, even if the caller cancelled.
            await Task.Delay(text == "Slow" ? 2000 : 120);
            if (text == "Timeout") return new(null, "timeout");
            if (text == "Revoke") current = false;
            string reply = text == "Empty" ? " " : text + " / " + instruction.Split('\n').Last();
            return new(new(1, Guid.NewGuid(), Guid.NewGuid(), 0, [reply]), null);
        });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(window.Content, "LocalGuidedFixture");
'@
    [IO.File]::WriteAllText("$folder/$replace", $source.Substring(0, $start) + $local + [Environment]::NewLine + $source.Substring($end))
    if ($Scenario -eq 'GuidedLarge') {
        $replace += ';GuidedWritingWindow.cs'
        $view = [IO.File]::ReadAllText("$code/GuidedWritingWindow.cs")
        $marker = 'Content = scroll;'
        if (!$view.Contains($marker)) { throw 'Guided writing page was not found.' }
        $enlarged = @'
        foreach (var control in new Control[] { source, criteria, submit, cancel, result, copy })
            control.FontSize = 28;
        status.FontSize = 28;
        if (recipe == GuidedWritingRecipe.CoverLetter)
        {
            scroll.MaxWidth = 340;
            scroll.MaxHeight = 400;
        }
        Content = scroll;
        AutomationProperties.SetItemStatus(Content, "Large guided labels");
'@
        [IO.File]::WriteAllText("$folder/GuidedWritingWindow.cs", $view.Replace($marker, $enlarged))
    }
} elseif ($Scenario -eq 'Chat') {
    $replace = 'ChatWindow.cs'
    $source = [IO.File]::ReadAllText("$code/$replace")
    $marker = 'this.passageShortcut = passageShortcut;'
    if ($source.Split([string[]]@($marker), [StringSplitOptions]::None).Length -ne 2) { throw 'Expected one Chat constructor.' }
    $local = @'
        int attempts = 0;
        this.account = null;
        this.plan = new Plan("offline-fixture", async (request, token) =>
        {
            int attempt = ++attempts;
            await Task.Delay(attempt == 1 ? 30000 : 100, token);
            if (attempt == 2) return new InferenceAttempt(null, "timeout");
            return new InferenceAttempt(new(request.SchemaVersion, request.ContextId, request.RequestId,
                request.Revision, ["Offline reply"]), null);
        });
        AutomationProperties.SetItemStatus(prompt, "Local fixture");
'@
    [IO.File]::WriteAllText("$folder/$replace", $source.Replace($marker, $marker + [Environment]::NewLine + $local))
} elseif ($Scenario -eq 'HighContrast') {
    # Exercise TypeOn's contrast branches without changing the desktop theme.
    # Keep the disconnected prompt read-only and leave sending disabled.
    $replace = 'WorkspaceLayout.cs;ChatWindow.cs;ChatWindow.Layout.cs'
    $observe = @"
        void ReportFocus()
        {
            bool visible = focusRing.Visibility == Visibility.Visible;
            bool valid = focusRing.ActualWidth > 0 && focusRing.ActualHeight > 0 &&
                focusRing.BorderThickness.Top >= 2 && !focusRing.IsHitTestVisible &&
                focusRing.BorderBrush is SolidColorBrush brush &&
                brush.Color.Equals(InlineCardPalette.ToXamlColor(System.Drawing.SystemColors.WindowText));
            AutomationProperties.SetItemStatus(prompt, !visible ? "Hidden" : valid ? "Outlined" : "Invalid");
        }
        focusRing.SizeChanged += (_, _) => ReportFocus();
        focusRing.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => ReportFocus());
"@
    $patches = @{
        'WorkspaceLayout.cs' = @('HighContrast => System.Windows.Forms.SystemInformation.HighContrast;', 'HighContrast => true;')
        'ChatWindow.cs' = @('commandsButton.IsEnabled = prompt.IsEnabled;', 'commandsButton.IsEnabled = false; prompt.IsReadOnly = true; prompt.IsEnabled = true; send.IsEnabled = false;')
        'ChatWindow.Layout.cs' = @('var shadow = new Border', $observe + [Environment]::NewLine + '        var shadow = new Border')
    }
    foreach ($name in $patches.Keys) {
        $source = [IO.File]::ReadAllText("$code/$name")
        $from, $to = $patches[$name]
        if ($source.Split([string[]]@($from), [StringSplitOptions]::None).Length -ne 2) { throw "Expected one contrast fixture target in $name." }
        [IO.File]::WriteAllText("$folder/$name", $source.Replace($from, $to))
    }
} elseif ($Scenario -eq 'WriterReflow') {
    # Constrain the writer only in this disposable build. Keep the real
    # monitor DPI, UI thread, layout, focus and insertion path.
    $replace = 'DraftWindow.Inline.cs'
    $source = [IO.File]::ReadAllText("$code/$replace")
    $trigger = 'more.Click += (_, _) => { details = !details; Refresh(); };'
    $area = 'var work = BrowserWorkArea(screen.WorkingArea, DisplayDpi(screen, SurfaceHandle) / 96d);'
    foreach ($needle in $trigger,$area) {
        if ($source.Split([string[]]@($needle), [StringSplitOptions]::None).Length -ne 2) { throw 'Writer layout fixture needs updating.' }
    }
    $key = 'layout.PreviewKeyDown += (_, key) => { if (key.Key == Windows.System.VirtualKey.F8) { key.Handled = true; constrainTestArea = !constrainTestArea; RefreshWriterPlacement(true); } };'
    $patched = $source.Replace($trigger, $trigger + $key)
    $patched = $patched.Replace('    internal void RefreshWriterPlacement(', '    private bool constrainTestArea; internal void RefreshWriterPlacement(')
    $patched = $patched.Replace($area, $area + ' if (constrainTestArea) work = new Rectangle(work.Left, work.Top, 360, 400);')
    [IO.File]::WriteAllText("$folder/$replace", $patched)
} elseif ($Scenario -eq 'ReducedMotion') {
    $replace = 'WorkspaceLayout.cs'
    $source = [IO.File]::ReadAllText("$code/$replace")
    $patched = $source.Replace('MotionEnabled => Settings.AnimationsEnabled && !HighContrast;', 'MotionEnabled => false;')
    if ($patched -eq $source) { throw 'The shared animation setting was not found.' }
    [IO.File]::WriteAllText("$folder/$replace", $patched)
} elseif ($Scenario -eq 'TrayOutage') {
    # Only the disposable build fails the first seven registrations. Leave the
    # real retry timer and the eighth call to Shell_NotifyIcon untouched.
    $source = [IO.File]::ReadAllText("$code/TrayIcon.cs")
    $needle = '        NotifyIconData data = IconData();'
    $start = $source.IndexOf('private bool Register()')
    if ($start -lt 0) { throw 'Missing tray registration method.' }
    $index = $source.IndexOf($needle, $start)
    if ($index -lt 0 -or $index -gt $start + 100) { throw 'Unexpected tray registration code.' }
    $fault = @"
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "--qa-draft-only") >= 0)
        {
            string log = System.IO.Path.Combine(AppContext.BaseDirectory, "tray-attempts.txt");
            System.IO.File.AppendAllText(log, Environment.TickCount64 + Environment.NewLine);
            if (++qaAttempts <= 7) return false;
        }
"@
    $patched = $source.Insert($index, $fault + [Environment]::NewLine).Insert($start, "private int qaAttempts;`r`n    ")
    [IO.File]::WriteAllText("$folder/TrayIcon.cs", $patched)
    $replace = 'TrayIcon.cs'
} else {
    $replace = 'LauncherChrome.cs;ChatWindow.Layout.cs;ChatWindow.cs'
    foreach ($name in 'LauncherChrome.cs','ChatWindow.Layout.cs','ChatWindow.cs') {
        $source = [IO.File]::ReadAllText("$code/$name")
        $scaled = [regex]::Replace($source, 'FontSize = (12|13|14|15|17|20)\b', {
            param($match)
            'FontSize = ' + (2 * [int]$match.Groups[1].Value)
        })
        if ($scaled -eq $source) { throw "No scalable labels found in $name." }
        $scaled = $scaled.Replace('MaxWidth = 370, MinWidth = 0', 'MaxWidth = 370, MinWidth = 0, FontSize = 28')
        [IO.File]::WriteAllText("$folder/$name", $scaled)
    }
}
@'
<Project>
<Target Name="DesktopFixture" BeforeTargets="CoreCompile" Condition="'$(MSBuildProjectName)' == 'WritingAssistant'">
  <PropertyGroup>
    <DefineConstants>$(DefineConstants);TYPEON_QA</DefineConstants>
  </PropertyGroup>
  <ItemGroup>
    <Compile Remove="REPLACE_SOURCES" />
    <Compile Include="$(MSBuildThisFileDirectory)*.cs" />
  </ItemGroup>
  <Message Text="Building isolated WinUI fixture" Importance="High" />
</Target>
</Project>
'@.Replace('REPLACE_SOURCES', $replace) | Set-Content -LiteralPath "$folder/fixture.targets" -Encoding utf8
dotnet build "$code/WritingAssistant.csproj" -c Release --no-restore -p:BuildProjectReferences=false `
    "-p:CustomAfterMicrosoftCommonTargets=$folder/fixture.targets" "-p:IntermediateOutputPath=$folder/obj/" "-p:OutputPath=$folder/bin/"
if ($LASTEXITCODE) { throw 'Desktop fixture build failed.' }
Write-Output "Desktop fixture build available at $folder/bin/WritingAssistant.exe"
