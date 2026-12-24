param([Parameter(Mandatory)][string]$OutputDirectory, [string]$AppPath, [string]$EditorPath,
    [switch]$CheckReflow, [switch]$Stale, [switch]$Dark, [switch]$NoDot, [switch]$HideApp, [switch]$Desk, [switch]$SimulatedProvider,
    [switch]$Shortcut, [switch]$CopyOnly, [switch]$InvokeDot, [switch]$Launcher, [switch]$Standalone,
    [ValidateRange(0,1000)][int]$DeskCycles = 0,
    [ValidateRange(0,1000)][int]$LauncherCycles = 0,
    [ValidateRange(0,100)][int]$DotCycles = 0,
    [switch]$CheckLiveRegion,
    [switch]$HoverOnly, [switch]$VideoFlow, [switch]$VideoReference, [switch]$InsertVideo, [switch]$HeldClick, [switch]$SwitchAway,
    [switch]$ResumeConnections, [switch]$VideoIdeas, [switch]$VideoEscape,
    [switch]$LockWhilePaused,
    [switch]$LiveLock,
    [switch]$WindowLock,
    [ValidateSet('SwitchField','EditAndClear','SessionLock','RapidUnlock')][string]$DuringGeneration,
    [ValidateSet('Touch','Pen')][string]$Tap,
    [switch]$ManualTap,
    [switch]$Rtl, [switch]$AtEdge,
    [ValidateRange(1,100)][int]$DeskInsertCycles = 1)
# Exercise only the disposable desktop profile and the synthetic native editor.
$ErrorActionPreference = 'Stop'
if ($ManualTap -and (!$Tap -or !$VideoFlow -or $SimulatedProvider -or $InsertVideo)) {
    throw 'Use -ManualTap with -Tap Touch or Pen and -VideoFlow in the offline test editor.'
}
if ($VideoEscape -and (!$VideoFlow -or !$SimulatedProvider -or $VideoReference -or $VideoIdeas -or $InsertVideo)) {
    throw 'Use -VideoEscape with -VideoFlow and the isolated -SimulatedProvider only.'
}
if ($VideoIdeas -and (!$VideoFlow -or !$SimulatedProvider -or $VideoReference -or $InsertVideo)) {
    throw 'Use -VideoIdeas with -VideoFlow and the isolated -SimulatedProvider only.'
}
if ($VideoReference -and (!$VideoFlow -or !$SimulatedProvider -or $InsertVideo -or $SwitchAway -or $HeldClick)) {
    throw 'Use -VideoReference with -VideoFlow and the isolated -SimulatedProvider only.'
}
if ($InsertVideo -and (!$VideoFlow -or $Desk -or $CopyOnly -or $Standalone -or $Stale)) {
    throw 'Use -InsertVideo with -VideoFlow and the disposable native editor.'
}
if ($LockWhilePaused -and !($Desk -and $ResumeConnections)) { throw 'Use -LockWhilePaused with -Desk -ResumeConnections.' }
if ($LockWhilePaused -and ($PSBoundParameters.Keys | Where-Object {
    $_ -notin 'LiveLock','LockWhilePaused','ResumeConnections','Desk','AppPath','OutputDirectory','Dark'
})) { throw 'Paused lock checks require only the disposable desk and optional -LiveLock.' }
$sessionTest = ($LiveLock -or $WindowLock) -and !$LockWhilePaused
if ($sessionTest -and (!$Desk -or ($LiveLock -and $WindowLock) -or ($PSBoundParameters.Keys | Where-Object {
    $_ -notin 'LiveLock','WindowLock','Desk','AppPath','OutputDirectory','Dark'
}))) { throw 'Use either -LiveLock or -WindowLock with -Desk alone in a disposable profile.' }
if ($DuringGeneration -and (!$SimulatedProvider -or ($Desk -and $DuringGeneration -notin 'SessionLock','RapidUnlock') -or
    $Standalone -or $CopyOnly -or $Stale -or $HoverOnly -or $DotCycles -or $DeskCycles -or $NoDot -or $HideApp)) {
    throw 'Use -DuringGeneration with -SimulatedProvider and an editable native field. SessionLock and RapidUnlock also support -Desk.'
}
if (($Rtl -or $AtEdge -or $Tap) -and ($Desk -or $Launcher -or $Standalone -or $Shortcut -or $InvokeDot -or $DotCycles -or $NoDot -or $HideApp)) {
    throw 'Use -Rtl, -AtEdge and -Tap only with the native writing marker.'
}
if ($Tap -and $HoverOnly) { throw 'A tap opens the writer and cannot be combined with -HoverOnly.' }
if ($HoverOnly -and ($Desk -or $Launcher -or $Standalone -or $Shortcut -or $InvokeDot -or $DotCycles -or $NoDot -or $HideApp)) {
    throw 'Use -HoverOnly with the native writing marker.'
}
if ($DeskCycles -and !$Desk) { throw 'Use -Desk for repeated focus checks.' }
if ($LauncherCycles -and (!$Standalone -or $Desk)) { throw 'Use -Standalone for repeated launcher checks.' }
if ($DotCycles -and ($Desk -or $NoDot -or $HideApp -or $Standalone -or $Launcher)) { throw 'Use -DotCycles with the native editor.' }
if ($DeskInsertCycles -gt 1 -and (!$Desk -or $DeskCycles -or $Stale -or $CopyOnly -or $Standalone -or $SimulatedProvider)) {
    throw 'Use -Desk alone for repeated insertion checks.'
}
& (Join-Path $PSScriptRoot 'Use-DesktopRuntime.ps1')
. (Join-Path $PSScriptRoot 'ReviewProbe.ps1')
$root = Split-Path -Parent $PSScriptRoot
$runtime = 'bin/Release/net10.0-windows10.0.19041.0/win-x64'
if (!$AppPath) { $AppPath = "$root/WritingAssistant/$runtime/WritingAssistant.exe" }
if (!$EditorPath) { $EditorPath = "$root/WritingAssistant.TestEditor/$runtime/WritingAssistant.TestEditor.exe" }
if (Get-Process WritingAssistant,WritingAssistant.TestEditor -ErrorAction SilentlyContinue) {
    throw 'Close other TypeOn instances and test editors before the writing check.'
}
$folder = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$trace = "$folder\focus.tsv"
$profilePath = (New-Item -ItemType Directory -Path "$folder\profile").FullName
$theme = if ($Dark) { 'Dark' } else { 'Light' }
@{mode=$theme} | ConvertTo-Json | Set-Content "$profilePath\appearance.json" -Encoding ascii
$hiddenApps = @()
if ($HideApp) { $hiddenApps += 'WritingAssistant.TestEditor.exe' }
$copyApps = @()
if ($CopyOnly) { $copyApps += 'WritingAssistant.TestEditor.exe' }
@{show=(!$NoDot);hiddenApps=$hiddenApps;copyOnlyApps=$copyApps} | ConvertTo-Json | Set-Content "$profilePath\writing-dot.json" -Encoding ascii
$options = @('--qa-test-editor-only', ('"--preferences-dir=' + $profilePath + '"'),
    ('"--exclusions-file=' + $folder + '\exclusions.json"'), ('"--focus-trace=' + $trace + '"'))
if ($Desk) {
    $options = @('--write','--qa-draft-only','--qa-review-window') + $options[1..3]
    '{"finished":true}' | Set-Content "$profilePath\first-use.json" -Encoding ascii
}
if ($CheckReflow) {
    $source = Join-Path (Split-Path (Split-Path $AppPath)) 'DraftWindow.Inline.cs'
    if (!(Test-Path $source) -or !(Select-String -LiteralPath $source -SimpleMatch 'if (constrainTestArea) work = new Rectangle' -Quiet)) {
        throw 'Use the isolated WriterReflow fixture.'
    }
}
if ($SimulatedProvider) {
    $source = Join-Path (Split-Path (Split-Path $AppPath)) 'MainWindow.Write.cs'
    if (!(Test-Path $source) -or !(Select-String -LiteralPath $source -SimpleMatch 'Offline writing fixture' -Quiet)) {
        throw 'Use only the isolated Writing fixture for provider simulations.'
    }
}
$assistant = $fixture = $null
$listener = $null
$dpi = [InlineProbe]::SetThreadDpiAwarenessContext([IntPtr](-4))
$cursor = New-Object InlineProbe+Point
$restore = [InlineProbe]::GetCursorPos([ref]$cursor)
. (Join-Path $PSScriptRoot 'WritingProbe.ps1')
function Invoke-SimulatedSessionChange {
    [InlineProbe]::SimulateSessionChange($assistant.Id, $true)
    Wait-InlineResult 'window lock cleanup' {
        Select-String -LiteralPath $trace -SimpleMatch 'SessionSuspended' -Quiet
    } | Out-Null
    [InlineProbe]::SimulateSessionChange($assistant.Id, $false)
    Wait-InlineResult 'window unlock recovery' {
        Select-String -LiteralPath $trace -SimpleMatch 'SessionResumed' -Quiet
    } | Out-Null
}
function Wait-LiveSessionChange {
    if (Select-String -LiteralPath $trace -SimpleMatch 'SessionResumed' -Quiet) {
        throw 'Unexpected earlier session change in this test.'
    }
    Write-Output 'READY for manual Windows lock and unlock. Leave TypeOn open.'
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while (!(Select-String -LiteralPath $trace -SimpleMatch 'SessionResumed' -Quiet)) {
        if ($assistant.HasExited) { throw 'The writer closed before Windows resumed.' }
        if ($timer.Elapsed.TotalMinutes -gt 5) {
            throw 'Windows lock and unlock were not observed within five minutes.'
        }
        Start-Sleep -Milliseconds 300
    }
    if (Select-String -LiteralPath $trace -SimpleMatch 'DraftRequested' -Quiet) {
        throw 'Unexpected provider request during manual test.'
    }
    $events = @(Get-Content -LiteralPath $trace | ForEach-Object { ($_ -split "`t")[2] } |
        Where-Object { $_ -in 'SessionSuspended','SessionResumed' })
    if (($events -join ',') -ne 'SessionSuspended,SessionResumed') { throw 'Incorrect Windows session event order.' }
}
function Move-ToFixtureField {
    $bounds = $field.Current.BoundingRectangle
    $center = New-Object InlineProbe+Point
    $center.X = $bounds.X + $bounds.Width / 2
    $center.Y = $bounds.Y + $bounds.Height / 2
    [InlineProbe]::Move($fixture.Id, $fixture.Id, [InlineProbe]::WindowFromPoint($center), $center.X, $center.Y, $false)
}
function Send-WritingKey($control, [string]$keys) {
    Add-Type -AssemblyName System.Windows.Forms
    $control.SetFocus()
    Wait-InlineResult 'keyboard focus in the requested writing control' {
        $current = [Windows.Automation.AutomationElement]::FocusedElement
        $current.Current.ProcessId -eq $assistant.Id -and $control.Current.HasKeyboardFocus
    } | Out-Null
    [System.Windows.Forms.SendKeys]::SendWait($keys)
}
try {
    $assistant = Start-Process -FilePath $AppPath -WindowStyle Hidden -ArgumentList $options -PassThru
    if ($Desk) {
        $fixture = $assistant
        . (Join-Path $PSScriptRoot 'DraftProbe.ps1')
        Wait-DraftDesk $assistant | Out-Null
        $field = Get-WritingControl 'Sample'
        if ($DeskCycles) {
            $dot = Get-WritingControl 'DeskWritingDot'
            $activate = $dot.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)
            $dismiss = $null
            $timings = for ($i = 1; $i -le $DeskCycles; $i++) {
                $clock = [Diagnostics.Stopwatch]::StartNew()
                $activate.Invoke()
                $entry = Wait-InlineResult 'focused empty writing prompt' {
                    $focus = [Windows.Automation.AutomationElement]::FocusedElement
                    if ($focus -and $focus.Current.ProcessId -eq $assistant.Id -and $focus.Current.AutomationId -eq 'WritingPrompt') { $focus }
                }
                $elapsed = $clock.Elapsed.TotalMilliseconds
                if ((Get-Value $entry) -ne '') { throw 'New session unexpectedly retained a prompt.' }
                if ($i % 20 -eq 2) {
                    Send-WritingKey $entry '^z'
                    if ((Get-Value $entry) -ne '') { throw 'Undo restored a discarded prompt.' }
                }
                if ($i % 20 -eq 1) {
                    Set-Value $entry 'Synthetic prompt to discard'
                    Invoke-WritingControl 'WritingManual'
                    $draft = Get-WritingControl 'WritingPreview'
                    Set-Value $draft 'Synthetic preview to discard'
                } elseif ($i % 20 -eq 2) {
                    Invoke-WritingControl 'WritingManual'
                    $draft = Get-WritingControl 'WritingPreview'
                    Send-WritingKey $draft '^z'
                    if ((Get-Value $draft) -ne '') { throw 'Undo restored a discarded preview.' }
                }
                if (!$dismiss) { $dismiss = (Get-WritingControl 'WritingClose').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern) }
                $dismiss.Invoke()
                Wait-InlineResult 'restored empty desk' { !$dot.Current.IsOffscreen -and $dot.Current.IsEnabled } | Out-Null
                if ($i -eq 1 -or $i % 10 -eq 0 -or $i -eq $DeskCycles) {
                    $assistant.Refresh()
                    [pscustomobject]@{ Cycle = $i; Handles = $assistant.HandleCount; Threads = $assistant.Threads.Count
                        PrivateMiB = [Math]::Round($assistant.PrivateMemorySize64/1MB,2)
                        WorkingSetMiB = [Math]::Round($assistant.WorkingSet64/1MB,2) } |
                        Export-Csv -NoTypeInformation -Append -Path "$folder/resources.csv"
                }
                $elapsed
            }
            if ((Get-Value $field) -ne '' -or (Select-String -LiteralPath $trace -Pattern 'DraftRequested|Synthetic prompt|Synthetic preview' -Quiet)) {
                throw 'Dismissal changed the desk, requested generation or leaked test text.'
            }
            $timings | Set-Content -Path "$folder/open-ms.txt"
            $p95 = ($timings | Sort-Object)[[Math]::Ceiling(.95 * $timings.Count) - 1]
            Write-Output ("PASS {0} desk focus and close cycles, p95 to observed prompt focus {1:N0} ms" -f $DeskCycles, $p95)
            return
        }
        Invoke-WritingControl 'DeskWritingDot'
    } else {
        $startup = [Diagnostics.Stopwatch]::StartNew()
        while (!(Test-Path $trace) -or !(Select-String -LiteralPath $trace -SimpleMatch 'FloatingLauncherShown' -Quiet)) {
            if ($assistant.HasExited -or $startup.Elapsed.TotalSeconds -gt 25) { throw 'TypeOn did not start.' }
            Start-Sleep -Milliseconds 100
        }
        $editorArgs = @(('"--writing-fixture=' + $folder + '\editor.json"'))
        if ($Rtl) { $editorArgs += '--rtl' }
        if ($AtEdge) { $editorArgs += '--at-edge' }
        $fixture = Start-Process -FilePath $EditorPath -ArgumentList $editorArgs -PassThru
        $field = Wait-InlineResult 'empty test field' { Find-OwnedElement $fixture 'Copied preview' -Edit }
        $fixture.Refresh()
        [InlineProbe]::ActivateEditor($fixture.Id, $fixture.MainWindowHandle)
        # UIA SetFocus on an already focused native Edit can make the child
        # HWND foreground. TypeOn correctly requires its verified top-level host.
        if (!$field.Current.HasKeyboardFocus) { $field.SetFocus() }
        [InlineProbe]::ActivateEditor($fixture.Id, $fixture.MainWindowHandle)
        Wait-InlineResult 'fixture focus in the top-level editor' {
            $field.Current.HasKeyboardFocus -and [InlineProbe]::GetForegroundWindow() -eq $fixture.MainWindowHandle
        } | Out-Null
        if ((Get-Value $field) -ne '') { throw 'Expected a blank starting field.' }
        if ($InvokeDot -or $DotCycles -or $Tap) {
            # A previous mouse test can leave the pointer over the next dot.
            # Keep direct invocation and idle measurements free of hover work.
            Move-ToFixtureField
        }
        if ($DotCycles) {
            for ($cycle = 1; $cycle -le $DotCycles; $cycle++) {
                Get-WritingControl 'ExternalWritingDot' | Out-Null
                if (!$field.Current.HasKeyboardFocus -or (Get-Value $field) -ne '') { throw 'Expected the same focused blank field.' }
                Set-Value $field 'Sample'
                Wait-InlineResult 'marker hidden after input' {
                    (Get-Value $field) -ceq 'Sample' -and !(Find-WritingControl 'ExternalWritingDot')
                } | Out-Null
                if (!$field.Current.HasKeyboardFocus) { throw 'Typing lost focus.' }
                Set-Value $field ''
            }
            Get-WritingControl 'ExternalWritingDot' | Out-Null
            if (Select-String -LiteralPath $trace -Pattern 'DraftPreparing|DraftRequested|DraftOpened' -Quiet) { throw 'Unexpected writer preparation or session.' }
            Write-Output "PASS $DotCycles typing, hide and reappear cycles"
            return
        }
        if ($NoDot -or $HideApp) {
            Start-Sleep -Seconds 2
            if ((Find-WritingControl 'ExternalWritingDot') -or (Select-String -LiteralPath $trace -SimpleMatch 'WritingDotShown' -Quiet)) {
                throw 'The disabled marker appeared.'
            }
            Write-Output 'PASS disabled writing dot'
            if (!(Select-String -LiteralPath $trace -SimpleMatch 'Captured' -Quiet)) { throw 'The editor was not being checked.' }
            if (!$Shortcut) { return }
        }
        if ($Launcher -or $Standalone) {
            Wait-InlineResult 'blank editor capture' { Select-String -LiteralPath $trace -SimpleMatch 'WritingDotShown' -Quiet } | Out-Null
            $owner = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $assistant.Id)
            $badge = Wait-InlineResult 'floating launcher' {
                [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $owner) |
                    Where-Object { !$_.Current.IsOffscreen -and $_.Current.Name -like 'TypeOn Floating Launcher*' } | Select-Object -First 1
            }
            Invoke-TestLauncher $badge
            Invoke-WritingControl 'OpenWritingTools'
            if ($LauncherCycles) {
                for ($cycle = 1; $cycle -le $LauncherCycles; $cycle++) {
                    Invoke-WritingControl 'FreeDraftButton'
                    $prompt = Get-WritingControl 'WritingPrompt'
                    if ((Get-Value $prompt) -ne '') { throw 'Launcher retained a prior prompt.' }
                    Set-Value $prompt "Synthetic launcher session $cycle"
                    if ($cycle % 2) { Invoke-WritingControl 'ReturnFromTool' }
                    else { Invoke-WritingControl 'WritingClose' }
                    Wait-InlineResult 'keyboard focus returned to Write for another app' {
                        $focused = [Windows.Automation.AutomationElement]::FocusedElement
                        $focused -and $focused.Current.ProcessId -eq $assistant.Id -and $focused.Current.AutomationId -eq 'FreeDraftButton'
                    } | Out-Null
                    if ($cycle -eq 1 -or $cycle % 10 -eq 0 -or $cycle -eq $LauncherCycles) {
                        $assistant.Refresh()
                        [pscustomobject]@{ Cycle = $cycle; Handles = $assistant.HandleCount
                            PrivateMiB = [Math]::Round($assistant.PrivateMemorySize64/1MB,2) } |
                            Export-Csv -NoTypeInformation -Append -Path "$folder/resources.csv"
                    }
                }
                if ((Get-Value $field) -ne '' -or (Select-String -LiteralPath $trace -Pattern 'DraftRequested|Synthetic launcher' -Quiet)) {
                    throw 'Unwanted edit, request or prompt in trace.'
                }
                Write-Output "PASS $LauncherCycles launcher sessions with Back and Close"
                return
            }
            if ($Standalone) { Invoke-WritingControl 'FreeDraftButton' }
            else { Invoke-WritingControl 'LauncherDraftButton' }
        } elseif ($Shortcut) {
            Add-Type -AssemblyName System.Windows.Forms
            if (!$field.Current.HasKeyboardFocus -or [InlineProbe]::GetForegroundWindow() -ne $fixture.MainWindowHandle) {
                throw 'The synthetic editor lost focus before the shortcut.'
            }
            [System.Windows.Forms.SendKeys]::SendWait('^+{F9}')
            Write-Output 'Invoked Draft or rewrite in the synthetic editor'
        } elseif ($InvokeDot) {
            Invoke-WritingControl 'ExternalWritingDot'
        } else {
            $dot = Get-WritingControl 'ExternalWritingDot'
            Wait-InlineResult 'writing dot center accepts pointer input' {
                Select-String -LiteralPath $trace -SimpleMatch 'WritingDotHittable' -Quiet
            } | Out-Null
            $rect = $dot.Current.BoundingRectangle
            $bounds = $field.Current.BoundingRectangle
            $p = New-Object InlineProbe+Point
            $p.X = $rect.X + $rect.Width / 2
            $p.Y = $rect.Y + $rect.Height / 2
            Add-Type -AssemblyName System.Windows.Forms
            Wait-InlineResult 'painted TypeOn accent inside the writing dot' { Test-WritingDotPaint $p } | Out-Null
            Write-Output 'PASS writing dot is painted and hit-testable'
            $dotHandle = [InlineProbe]::GetAncestor([InlineProbe]::WindowFromPoint($p),2)
            $scale = [InlineProbe]::GetDpiForWindow($dotHandle) / 96.0
            $caret = [InlineProbe]::NativeCaret($fixture.Id)
            $work = [Windows.Forms.Screen]::FromPoint([Drawing.Point]::new($caret.X, $caret.Y)).WorkingArea
            $radius = [math]::Round(16 * $scale)
            $offset = $(if ($Rtl) { 1 } else { -1 }) * [math]::Round(17 * $scale)
            $dx = $p.X - [math]::Max($work.Left+$radius,[math]::Min($work.Right-$radius,$caret.X+$offset))
            $dy = $p.Y - [math]::Max($work.Top+$radius,[math]::Min($work.Bottom-$radius,$caret.Y))
            if ([Math]::Abs($dx) -gt 2 -or [Math]::Abs($dy) -gt 2) {
                throw "Missed caret offset by ($dx,$dy) pixels. RTL=$Rtl, edge=$AtEdge, marker=$rect, field=$bounds."
            }
            Write-Output "PASS native caret offset error ($dx,$dy) pixels"
            if ($Tap) {
                if (!$field.Current.HasKeyboardFocus -or (Get-Value $field) -ne '') { throw 'Expected the blank editor.' }
                if ($ManualTap) {
                    Write-Output "READY. Tap the TypeOn dot once with $Tap within 45 seconds. Do not type or select a suggestion."
                    Wait-InlineResult 'manual marker activation' {
                        Select-String -LiteralPath $trace -SimpleMatch 'WritingDotClicked' -Quiet
                    } 45 | Out-Null
                } else {
                    [InlineProbe]::TapMarker($fixture.Id, $assistant.Id, $dotHandle, $p, $Tap -eq 'Pen')
                }
            } else {
                # Hover after the initial five attachment checks have elapsed.
                if ($HoverOnly) { Start-Sleep -Milliseconds 900 }
                [InlineProbe]::Hover($fixture.Id, $assistant.Id, [InlineProbe]::WindowFromPoint($p), $p.X, $p.Y)
                Start-Sleep -Milliseconds 300
                $outer = New-Object InlineProbe+Point
                # UIA can return the clipped 18-DIP region. Probe between the
                # resting and expanded radii using the actual window DPI.
                $outer.X = $p.X + [Math]::Round(12 * $scale)
                $outer.Y = $p.Y
                # Focus notifications can briefly revoke and recapture the same
                # marker during hover. Never click a different window.
                Wait-InlineResult 'pencil over the original marker' {
                    [InlineProbe]::GetAncestor([InlineProbe]::WindowFromPoint($outer),2) -eq $dotHandle
                } | Out-Null
                if (!$field.Current.HasKeyboardFocus) { throw 'Hover stole focus.' }
                if ($HoverOnly) {
                    $hoverPoint = New-Object InlineProbe+Point
                    Wait-InlineResult 'empty writer prepared on hover' {
                        if (![InlineProbe]::GetCursorPos([ref]$hoverPoint) -or
                            [InlineProbe]::GetAncestor([InlineProbe]::WindowFromPoint($hoverPoint),2) -ne $dotHandle) {
                            throw 'The pointer left the marker during hover.'
                        }
                        Select-String -LiteralPath $trace -SimpleMatch 'DraftPrepared' -Quiet
                    } | Out-Null
                    if (!$field.Current.HasKeyboardFocus -or (Get-Value $field) -ne '' -or (Find-WritingControl 'WritingPrompt')) {
                        throw 'Preparing the writer changed the field or displayed a prompt.'
                    }
                    Move-ToFixtureField
                    Wait-InlineResult 'pencil collapsed back to a clickable dot' {
                        [InlineProbe]::GetAncestor([InlineProbe]::WindowFromPoint($p),2) -eq $dotHandle -and
                            [InlineProbe]::GetAncestor([InlineProbe]::WindowFromPoint($outer),2) -ne $dotHandle
                    } | Out-Null
                    Set-Value $field 'Keep this text.'
                    Wait-InlineResult 'marker disappeared after typing' { !(Find-WritingControl 'ExternalWritingDot') } | Out-Null
                    if (!$field.Current.HasKeyboardFocus -or (Get-Value $field) -cne 'Keep this text.' -or
                        (Select-String -LiteralPath $trace -Pattern 'DraftOpening|DraftRequested|DraftApplied' -Quiet)) {
                        throw 'Hovering started a writing session, requested AI or interfered with typing.'
                    }
                    Write-Output 'PASS hover preparation stayed hidden, preserved focus and allowed immediate typing'
                    return
                }
                [InlineProbe]::Move($fixture.Id, $assistant.Id, [InlineProbe]::WindowFromPoint($p), $p.X, $p.Y, $true)
            }
        }
    }
    $prompt = Get-WritingControl 'WritingPrompt'
    if ($Desk -or !($Launcher -or $Standalone)) {
        # Check after the temporary topmost activation handoff has settled.
        Start-Sleep -Milliseconds 350
        Wait-InlineResult 'unobscured writing prompt above editor' {
            Test-WritingPromptFront $prompt
        } | Out-Null
        Write-Output 'PASS writer is focused and unobscured across the prompt'
        Add-Type -AssemblyName System.Windows.Forms
        $surface = if ([Windows.Forms.SystemInformation]::HighContrast) {
            [Drawing.ColorTranslator]::ToWin32([Drawing.SystemColors]::Window)
        } elseif ($Dark) { 0x2b211b } else { 0xffffff }
        Wait-InlineResult 'writer matches the active surface color' {
            $card = [Windows.Automation.AutomationElement]::FromHandle([InlineProbe]::GetForegroundWindow()).Current
            if ($card.ProcessId -ne $assistant.Id) { return $false }
            $rect = $card.BoundingRectangle
            $point = New-Object InlineProbe+Point
            $point.X = $rect.Left + $rect.Width / 2
            $point.Y = $rect.Top + [Math]::Round(7 * [InlineProbe]::GetDpiForWindow([IntPtr]$card.NativeWindowHandle) / 96)
            [InlineProbe]::MarkerPainted($assistant.Id, $point, $surface)
        } | Out-Null
        Write-Output "PASS writer uses the expected surface with theme $theme and high contrast $([Windows.Forms.SystemInformation]::HighContrast)"
        if ($Shortcut) {
            Get-WritingControl 'WritingSession' | Out-Null
            if (Find-WritingControl 'WritingMarkerSession') { throw 'Shortcut looked like a pencil session.' }
        } elseif (!$Desk -and !$Launcher -and !$Standalone) {
            Get-WritingControl 'WritingMarkerSession' | Out-Null
        }
    }
    if ($Tap) {
        Wait-InlineResult 'single tap opening the writer' {
            Select-String -LiteralPath $trace -SimpleMatch 'DraftOpened' -Quiet
        } | Out-Null
        foreach ($event in 'WritingDotClicked','DraftOpened') {
            if (@(Select-String -LiteralPath $trace -SimpleMatch $event).Count -ne 1) {
                throw "Expected one $event for one $Tap contact."
            }
        }
        if ($ManualTap) {
            if ((Get-Value $field) -ne '') { throw 'Manual activation changed the destination.' }
            Write-Output "PASS one focused writer and unchanged field. Operator must confirm $Tap input."
            return
        }
        Write-Output "PASS synthetic $Tap contact opened one writer without mouse hover"
    }
    if ($CheckReflow) {
        $brief = 'Keep my prompt during display changes.'
        Set-Value $prompt $brief
        $prompt.SetFocus()
        Start-Sleep -Milliseconds 350
        $writer = [Windows.Automation.AutomationElement]::FromHandle([InlineProbe]::GetForegroundWindow())
        $original = $writer.Current.BoundingRectangle
        $originalPromptHeight = $prompt.Current.BoundingRectangle.Height
        $work = [Windows.Forms.Screen]::FromHandle([IntPtr]$writer.Current.NativeWindowHandle).WorkingArea
        foreach ($cycle in 1..3) {
            [Windows.Forms.SendKeys]::SendWait('{F8}')
            Wait-InlineResult 'card fits smaller work area' {
                $small = $writer.Current.BoundingRectangle
                $small.Left -ge $work.Left -and $small.Top -ge $work.Top -and $small.Width -eq 360 -and
                    $small.Right -le $work.Left+360 -and $small.Bottom -le $work.Top+400
            } | Out-Null
            if ((Get-Value $prompt) -cne $brief) { throw 'Prompt changed after shrinking the work area.' }
            [Windows.Forms.SendKeys]::SendWait('{F8}')
            Start-Sleep -Milliseconds 400
            Wait-InlineResult 'writer returned to original anchor' {
                $writer.Current.BoundingRectangle -eq $original -and $prompt.Current.BoundingRectangle.Height -eq $originalPromptHeight
            } | Out-Null
            if ((Get-Value $prompt) -cne $brief -or !(Test-WritingPromptFront $prompt)) {
                throw 'Prompt text or focus lost during reflow.'
            }
        }
        Set-Value $prompt ''
        Write-Output 'PASS three work area changes with prompt, focus and original placement restored'
    }
    if ($prompt.Current.Name -ne 'Ask TypeOn to help me write') { throw 'Missing accessible prompt label.' }
    if ($VideoFlow) {
        Invoke-WritingControl 'WritingMore'
        $context = Get-WritingControl 'WritingContext'
        Send-WritingKey $context '{END}'
        Wait-InlineResult 'video starters' { (Get-WritingControl 'WritingStarter0').Current.Name -eq 'Describe the video you want' } | Out-Null
        if ($VideoIdeas) {
            $notice = (Get-WritingControl 'WritingDisclosure').Current.Name
            if ($notice -notlike '*first suggestion sends*writing category and language*') {
                throw 'Video tools did not disclose both the starter and AI suggestions requests.'
            }
            Invoke-WritingControl 'WritingIdeas'
            Wait-InlineResult 'generated video ideas' { (Get-WritingControl 'WritingStarter1').Current.Name -eq 'Plan a scene' } | Out-Null
            if ((Get-WritingControl 'WritingDisclosure').Current.Name -like '*first suggestion sends*') {
                throw 'Generated idea retained the instant generation disclosure.'
            }
            Invoke-WritingControl 'WritingMore'
            Invoke-WritingControl 'WritingStarter0'
            Wait-InlineResult 'editable echoed starter' { (Get-Value $prompt).StartsWith('Invent an original short cinematic scene.') } | Out-Null
            Invoke-WritingControl 'WritingBackToStarters'
            Invoke-WritingControl 'WritingStarter1'
            Wait-InlineResult 'scene starter' { (Get-Value $prompt) -eq 'Film [subject] in [location] at [time].' } | Out-Null
            foreach ($brief in 'Film  in Rome at noon.', 'Film rain in  at noon.', 'Film rain in Rome at .') {
                Set-Value $prompt $brief
        $prompt.SetFocus()
                Wait-InlineResult 'missing scene detail' { (Get-WritingControl 'WritingStatus').Current.Name -like 'Fill in the starter*' } | Out-Null
                Send-WritingKey $prompt '^{ENTER}'
                if (Find-WritingControl 'WritingGenerate') { throw 'Empty scene detail enabled generation.' }
            }
            Set-Value $prompt 'Film rain in Rome at noon.'
            Get-WritingControl 'WritingGenerate' | Out-Null
            if (@(Select-String -LiteralPath $trace -SimpleMatch 'DraftRequested').Count -ne 1 -or (Get-Value $field) -ne '') {
                throw 'Unexpected generation or insertion from a generated starter.'
            }
            Write-Output 'PASS echoed video chip stayed editable and all three fields required details without a second request'
            return
        }
        Invoke-WritingControl 'WritingMore'
        if ((Get-WritingControl 'WritingStarter1').Current.Name -ne 'Give a reference or idea') { throw 'Missing reference starter.' }
        if (Find-WritingControl 'WritingStarter2') { throw 'Unexpected third chip.' }
        Start-Sleep -Milliseconds 400
        if ($VideoReference) {
            Invoke-WritingControl 'WritingStarter1'
            Wait-InlineResult 'reference placeholder' { (Get-Value $prompt).Contains('[your reference or idea]') } | Out-Null
            $seed = Get-Value $prompt
            Set-Value $prompt ($seed + ' At sunset.')
            Send-WritingKey $prompt '^{ENTER}'
            Start-Sleep -Milliseconds 300
            if ((Find-WritingControl 'WritingGenerate') -or (Select-String -LiteralPath $trace -SimpleMatch 'DraftRequested' -Quiet)) {
                throw 'The incomplete reference allowed a request.'
            }
            Set-Value $prompt ($seed.Replace('[your reference or idea]', '  '))
            Wait-InlineResult 'empty reference guidance' {
                (Get-WritingControl 'WritingStatus').Current.Name -eq 'Add your reference or idea before generating.'
            } | Out-Null
            if (Find-WritingControl 'WritingGenerate') { throw 'A blank reference enabled generation.' }
            Set-Value $prompt 'A short brief'
            Send-WritingKey $prompt '^{END}{ENTER}abc'
            Wait-InlineResult 'Enter adds a line without submitting' {
                (Get-Value $prompt) -match '^A short brief[\r\n]+abc$'
            } | Out-Null
            $hint = Get-WritingControl 'WritingKeyboardHint'
            if ($hint.Current.Name -notlike '*Ctrl+Enter*new line*') { throw 'Missing keyboard hint.' }
            Send-WritingKey $prompt '{TAB}'
            Wait-InlineResult 'Tab reaches Draft' { (Get-WritingControl 'WritingGenerate').Current.HasKeyboardFocus } | Out-Null
            Write-Output 'PASS Enter newline, Ctrl+Enter guidance and Tab order'
            Set-Value $prompt ($seed.Replace('[your reference or idea]', 'a bronze kite over a salt lake'))
            Invoke-WritingControl 'WritingGenerate'
            if ($env:TYPEON_QA_SLOW_FIRST -eq '1') {
                $hostWindow = [Windows.Automation.AutomationElement]::FromHandle([InlineProbe]::GetForegroundWindow())
                if ($hostWindow.Current.ProcessId -ne $assistant.Id) { throw 'Writer lost focus.' }
                $waiting = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, 'Waiting for a response...')
                Wait-InlineResult 'delayed response feedback' {
                    $message = $hostWindow.FindFirst([Windows.Automation.TreeScope]::Descendants, $waiting)
                    $message -and !$message.Current.IsOffscreen
                } | Out-Null
                Write-Output 'PASS waiting feedback before first text'
            }
            $draft = Get-WritingControl 'WritingPreview'
            if ((Get-Value $draft) -ne 'A bronze kite dips over a salt lake at sunset.') { throw 'Unexpected reference brief.' }
            Wait-InlineResult 'disclosure clears fixed footer' {
                $notice = Find-WritingControl 'WritingDisclosure'
                $button = Find-WritingControl 'WritingInsert'
                $notice -and $button -and $notice.Current.BoundingRectangle.Bottom -lt $button.Current.BoundingRectangle.Top
            } | Out-Null
            Write-Output 'PASS result disclosure above Insert'
            $edited = 'A bronze kite dips over a salt lake at dawn.'
            Set-Value $draft $edited
            $change = Get-WritingControl 'WritingChanges'
            Set-Value $change 'Make it a silent tracking shot.'
            Send-WritingKey $change '^{ENTER}'
            Wait-InlineResult 'revision of the edited draft' {
                (Get-Value (Get-WritingControl 'WritingPreview')) -eq 'Silently track a bronze kite over a salt lake at dawn.'
            } | Out-Null
            Invoke-WritingControl 'WritingPrevious'
            Wait-InlineResult 'previous edited version' { (Get-Value (Get-WritingControl 'WritingPreview')) -eq $edited } | Out-Null
            if (@(Select-String -LiteralPath $trace -SimpleMatch 'DraftRequested').Count -ne 2 -or
                (Get-Value $field) -ne '' -or (Get-Value (Get-WritingControl 'WritingChanges')) -ne '') {
                throw 'Unexpected request, insertion or retained revision.'
            }
            Write-Output 'PASS incomplete reference blocked, edited draft revised, Previous restored the edit and editor stayed empty'
            return
        }
        if ($VideoEscape) {
            Send-WritingKey (Get-WritingControl 'WritingStarter0') '{ENTER}'
            Get-WritingControl 'WritingPartial' | Out-Null
            Wait-InlineResult 'delayed video reply pending' {
                Select-String -LiteralPath $trace -SimpleMatch 'FixtureVideoReplyPending' -Quiet
            } | Out-Null
            $stopButton = Get-WritingControl 'WritingStop'
            if (!$stopButton.Current.HasKeyboardFocus) { throw 'Keyboard generation did not focus Stop.' }
            if ([Windows.Automation.AutomationElement]::FocusedElement.Current.ProcessId -ne $assistant.Id) {
                throw 'Writer lost focus before Escape.'
            }
            [Windows.Forms.SendKeys]::SendWait('{ESC}')
            $entry = Get-WritingControl 'WritingPrompt'
            Wait-InlineResult 'Escape restored the focused brief' {
                $entry.Current.HasKeyboardFocus -and (Get-Value $entry).StartsWith('Invent an original')
            } | Out-Null
            if ((Get-WritingControl 'WritingStatus').Current.Name -ne 'Request stopped.') {
                throw 'Missing cancellation acknowledgement.'
            }
            Set-Value $entry 'A new scene in the mountains'
            Wait-InlineResult 'late video reply after Escape' {
                Select-String -LiteralPath $trace -SimpleMatch 'FixtureVideoReplyAfterStop' -Quiet
            } | Out-Null
            if (Select-String -LiteralPath $trace -SimpleMatch 'DraftPreviewShown' -Quiet) {
                throw 'Late video reply reached the preview.'
            }
            if ((Find-WritingControl 'WritingPartial') -or (Find-WritingControl 'WritingPreview') -or
                (Find-WritingControl 'WritingStatus').Current.Name -eq 'Request stopped.' -or
                (Get-Value $entry) -ne 'A new scene in the mountains' -or (Get-Value $field) -ne '') {
                throw 'Editing after Escape left stale feedback, replaced the brief or changed the destination.'
            }
            Write-Output 'PASS keyboard generation, Stop focus, Escape, editing and late reply isolation'
            return
        }
        Invoke-WritingControl 'WritingStarter0'
        if ($SimulatedProvider) {
            Get-WritingControl 'WritingPartial' | Out-Null
            Wait-InlineResult 'long partial text scrolls independently' {
                $scroll = Find-WritingControl 'WritingStreamScroll'
                $scroll -and $scroll.GetCurrentPropertyValue([Windows.Automation.ScrollPattern]::VerticallyScrollableProperty) -eq $true
            } | Out-Null
            Start-Sleep -Milliseconds 500
            if (!(Find-WritingControl 'WritingStop') -or (Find-WritingControl 'WritingInsert')) { throw 'Unsafe partial output.' }
            Invoke-WritingControl 'WritingStop'
            Get-WritingControl 'WritingPrompt' | Out-Null
            if ((Find-WritingControl 'WritingPartial') -or (Get-Value $field) -ne '') { throw 'Stop retained partial output or edited the field.' }
            Invoke-WritingControl 'WritingGenerate'
            Get-WritingControl 'WritingPartial' | Out-Null
            Write-Output 'PASS long stream scrolled with Stop visible, cancellation and retry'
        }
        $draft = Get-WritingControl 'WritingPreview'
        if ($SimulatedProvider -and !(Get-Value $draft).StartsWith('At dawn,')) { throw 'Late response replaced the current preview.' }
        if ((Get-Value $draft).Length -lt 10 -or (Get-Value $field) -ne '') { throw 'Expected an isolated preview.' }
        Write-Output 'PASS video chips and preview without insertion'
        if ($InsertVideo) {
            $expectedVideo = Get-Value $draft
            Invoke-WritingControl 'WritingInsert'
            Wait-InlineResult 'exact video prompt and editor focus' {
                $field.Current.HasKeyboardFocus -and (Get-Value $field) -eq $expectedVideo
            } | Out-Null
            [InlineProbe]::Undo($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle)
            Wait-InlineResult 'one-step Undo of video prompt' { (Get-Value $field) -eq '' } | Out-Null
            Write-Output 'PASS exact video prompt insertion, focus return and single Undo'
            return
        }
        Start-Sleep -Milliseconds 400
        $bounds = $field.Current.BoundingRectangle
        $p = New-Object InlineProbe+Point
        $p.X = $bounds.Right - 15
        $p.Y = $bounds.Top + 8
        if ($SwitchAway) {
            $original = Get-Value $draft
            [InlineProbe]::Move($assistant.Id, $fixture.Id, [InlineProbe]::WindowFromPoint($p), $p.X, $p.Y, $false)
            [InlineProbe]::ActivateEditor($fixture.Id, $fixture.MainWindowHandle)
            Wait-InlineResult 'editor active without a click' { [InlineProbe]::GetForegroundWindow() -eq $fixture.MainWindowHandle } | Out-Null
            Start-Sleep -Milliseconds 600
            if ((Get-Value (Get-WritingControl 'WritingPreview')) -ne $original -or (Get-Value $field) -ne '') {
                throw 'Switching windows discarded or inserted a draft.'
            }
            Write-Output 'PASS focus change without a click kept the preview'
            return
        }
        if ($HeldClick) {
            # Keep the primary button down through deactivation. A capture
            # event after release must not mask a wrong physical button check.
            [InlineProbe]::HoldClick($assistant.Id, $fixture.Id, [InlineProbe]::WindowFromPoint($p), $p.X, $p.Y, 450)
            Wait-InlineResult 'primary button dismissal during deactivation' {
                Select-String -LiteralPath $trace -SimpleMatch 'DraftOutsidePress' -Quiet
            } | Out-Null
        } else {
            [InlineProbe]::Move($assistant.Id, $fixture.Id, [InlineProbe]::WindowFromPoint($p), $p.X, $p.Y, $true)
        }
        Wait-InlineResult 'outside click closes preview' { !(Find-WritingControl 'WritingPreview') } | Out-Null
        if ((Get-Value $field) -ne '') { throw 'Dismissal changed the destination.' }
        Write-Output 'PASS outside click closed writer and left field empty'
        return
    }
    if ($CheckLiveRegion) {
        $interop = (Resolve-Path (Join-Path (Split-Path $AppPath) 'Interop.UIAutomationClient.dll')).Path
        Add-Type -Path $interop
        Add-Type -ReferencedAssemblies $interop -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Threading;
using Interop.UIAutomationClient;
[ComVisible(true)]
public sealed class WritingStatusListener : IUIAutomationEventHandler, IDisposable {
    private readonly IUIAutomation uia = new CUIAutomation();
    private readonly IUIAutomationElement owner;
    private readonly int process;
    private int heard;
    private const int Change = UIA_EventIds.UIA_LiveRegionChangedEventId;
    public WritingStatusListener(IntPtr window, int pid) {
        owner = uia.ElementFromHandle(window);
        process = pid;
        if (owner.CurrentProcessId != pid) throw new InvalidOperationException("Writer changed.");
        uia.AddAutomationEventHandler(Change, owner, TreeScope.TreeScope_Subtree, null, this);
    }
    public void HandleAutomationEvent(IUIAutomationElement sender, int id) {
        try {
            if (id == Change && sender.CurrentProcessId == process &&
                sender.CurrentAutomationId == "WritingStatus" &&
                sender.CurrentName == "Add the details you want to include." &&
                Convert.ToInt32(sender.GetCurrentPropertyValue(UIA_PropertyIds.UIA_LiveSettingPropertyId)) == 1)
                Interlocked.Exchange(ref heard, 1);
        } catch (COMException) { }
    }
    public bool Heard { get { return Volatile.Read(ref heard) != 0; } }
    public void Dispose() { uia.RemoveAutomationEventHandler(Change, owner, this); }
}
'@
        $listener = [WritingStatusListener]::new([InlineProbe]::GetForegroundWindow(), $assistant.Id)
    }
    Invoke-WritingControl 'WritingStarter0'
    if ($listener) {
        Wait-InlineResult 'polite live-region event with the starter instruction' { $listener.Heard } | Out-Null
        $listener.Dispose()
        $listener = $null
        Write-Output 'PASS UI Automation received the starter instruction as a polite live-region event'
    }
    Invoke-WritingControl 'WritingBackToStarters'
    Wait-InlineResult 'returned to unedited starters' { (Get-Value $prompt) -eq '' } | Out-Null
    if ($sessionTest -or $DuringGeneration -in 'SessionLock','RapidUnlock') {
        Set-Value $prompt 'Previous session'
        Invoke-WritingControl 'WritingManual'
        Set-Value (Get-WritingControl 'WritingPreview') 'Old preview'
        Invoke-WritingControl 'WritingEdit'
        $prompt = Get-WritingControl 'WritingPrompt'
        if ($WindowLock) {
            $expected = 'SessionSuspended,SessionResumed'
            Invoke-SimulatedSessionChange
        } elseif ($LiveLock) {
            Set-Value $prompt 'Local lock test'
            if ((Get-Value $prompt) -ne 'Local lock test') { throw 'Test prompt unavailable.' }
            $expected = 'SessionSuspended,SessionResumed'
            Wait-LiveSessionChange
        } elseif ($DuringGeneration -eq 'RapidUnlock') {
            Set-Value $prompt 'rapid interruption'
            $expected = 'FixtureRapidResumeBlocked,SessionSuspended,SessionResumed,FixtureLateSessionReply'
        } else {
            Set-Value $prompt 'session interruption'
            $expected = 'SessionSuspended,FixtureLockedAfterReconnect,SessionResumed,FixtureLateSessionReply'
        }
        if (!$sessionTest) {
            Invoke-WritingControl 'WritingGenerate'
            Wait-InlineResult 'fixture reply after unlock' {
                Select-String -LiteralPath $trace -SimpleMatch 'FixtureLateSessionReply' -Quiet
            } | Out-Null
        }
        $events = @(Get-Content -LiteralPath $trace | ForEach-Object { $_.Split([char]9)[2] } |
            Where-Object { $_ -in 'SessionSuspended','FixtureRapidResumeBlocked','FixtureLockedAfterReconnect','SessionResumed','FixtureLateSessionReply' })
        if (($events -join ',') -ne $expected -or
            (Find-WritingControl 'WritingPrompt') -or (Find-WritingControl 'WritingPreview') -or (Get-Value $field) -ne '') {
            throw 'Session interruption failed to cancel the request, clear the writer or preserve the editor.'
        }
        if ($Desk) { Invoke-WritingControl 'DeskWritingDot' }
        else {
            if ($Launcher -and (Find-WritingControl 'LauncherDraftButton')) {
                throw 'The launcher retained its pre-lock editor.'
            }
            [InlineProbe]::ActivateEditor($fixture.Id, $fixture.MainWindowHandle)
            $field.SetFocus()
            # UIA can promote the EDIT child itself to foreground. Require
            # the actual editor window before asking TypeOn to recapture.
            [InlineProbe]::ActivateEditor($fixture.Id, $fixture.MainWindowHandle)
            Wait-InlineResult 'original editor foreground after unlock' {
                $field.Current.HasKeyboardFocus -and [InlineProbe]::GetForegroundWindow() -eq $fixture.MainWindowHandle
            } | Out-Null
            Invoke-WritingControl 'ExternalWritingDot'
        }
        $fresh = Get-WritingControl 'WritingPrompt'
        Send-WritingKey $fresh '^z'
        if ((Get-Value $fresh) -ne '' -or (Find-WritingControl 'WritingPreview') -or
            (Select-String -LiteralPath $trace -Pattern 'DraftPreviewShown|DraftApplied|DraftUnconfirmed' -Quiet)) {
            throw 'An interrupted session leaked into the next writer.'
        }
        Invoke-WritingControl 'WritingManual'
        $newPreview = Get-WritingControl 'WritingPreview'
        Send-WritingKey $newPreview '^z'
        if ((Get-Value $newPreview) -ne '') { throw 'The old draft was restored after unlock.' }
        Set-Value $newPreview 'Fresh draft after unlock.'
        Invoke-WritingControl 'WritingInsert'
        Wait-InlineResult 'new destination permission after unlock' {
            $field.Current.HasKeyboardFocus -and (Get-Value $field) -ceq 'Fresh draft after unlock.' -and
                (Select-String -LiteralPath $trace -SimpleMatch 'DraftApplied' -Quiet)
        } | Out-Null
        if ($Desk) { Invoke-WritingControl 'UndoDraft' }
        else { [InlineProbe]::Undo($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle) }
        Wait-InlineResult 'single Undo of fresh draft' { (Get-Value $field) -eq '' } | Out-Null
        if ($LiveLock) { Write-Output 'PASS live Windows suspend and resume, empty writer, fresh insertion and single Undo' }
        elseif ($WindowLock) { Write-Output 'PASS simulated window messages, empty writer, fresh insertion and single Undo' }
        else { Write-Output "PASS simulated $DuringGeneration, cancellation, empty writer, fresh insertion and single Undo" }
        return
    }
    if ($DuringGeneration) {
        $other = Wait-InlineResult 'second editor' { Find-OwnedElement $fixture 'Plain draft' -Edit }
        $original = Get-Value $other
        Set-Value $prompt 'destination race'
        Invoke-WritingControl 'WritingGenerate'
        Wait-InlineResult 'provider awaiting destination change' {
            Select-String -LiteralPath $trace -SimpleMatch 'FixtureWaitingForDestinationChange' -Quiet
        } | Out-Null
        if ($DuringGeneration -eq 'SwitchField') {
            [InlineProbe]::ActivateEditor($fixture.Id, $fixture.MainWindowHandle)
            $other.SetFocus()
            Wait-InlineResult 'second editor focused' { $other.Current.HasKeyboardFocus } | Out-Null
        } else {
            Set-Value $field 'Transient edit'
            if ((Get-Value $field) -cne 'Transient edit') { throw 'Transient edit was not observed.' }
            Set-Value $field ''
        }
        Wait-InlineResult 'late provider response after cancellation' {
            Select-String -LiteralPath $trace -SimpleMatch 'FixtureReturningAfterCancellation' -Quiet
        } | Out-Null
        if ($DuringGeneration -eq 'SwitchField' -and !$other.Current.HasKeyboardFocus) {
            throw 'The cancelled request stole focus from the second editor.'
        }
        if ((Get-Value $prompt) -cne 'destination race' -or (Find-WritingControl 'WritingPreview') -or
            !(Select-String -LiteralPath $trace -SimpleMatch 'DraftStale' -Quiet)) {
            throw 'The writer lost the brief, accepted a late response or kept a stale target.'
        }
        Invoke-WritingControl 'WritingManual'
        $preview = Get-WritingControl 'WritingPreview'
        Set-Value $preview 'Manual recovery'
        Get-WritingControl 'WritingCopy' | Out-Null
        if ((Find-WritingControl 'WritingInsert') -or (Get-Value $field) -ne '' -or
            ![string]::Equals((Get-Value $other), $original, [StringComparison]::Ordinal) -or
            (Select-String -LiteralPath $trace -Pattern 'DraftPreviewShown|DraftApplied|DraftUnconfirmed' -Quiet)) {
            throw 'The stale writer regained insertion or changed an editor.'
        }
        Write-Output "PASS $DuringGeneration cancelled generation, ignored late delivery and preserved both fields and Copy"
        return
    }
    if ($SimulatedProvider) {
        Set-Value $prompt 'Unfinished composition'
        Send-WritingKey $prompt '{F8}'
        Wait-InlineResult 'simulated composition active' { $prompt.Current.ItemStatus -eq 'Composing' } | Out-Null
        Send-WritingKey $prompt '^{ENTER}'
        Send-WritingKey $prompt '{ESC}'
        Send-WritingKey $prompt '{F9}'
        Wait-InlineResult 'simulated composition ended' { $prompt.Current.ItemStatus -eq 'Ended' } | Out-Null
        if (!(Find-WritingControl 'WritingPrompt') -or (Find-WritingControl 'WritingPreview') -or
            (Select-String -LiteralPath $trace -SimpleMatch 'DraftRequested' -Quiet)) {
            throw 'A writer shortcut intercepted composition.'
        }
        Set-Value $prompt ''
        Write-Output 'PASS Ctrl+Enter and Escape left the writer open without submitting during simulated composition'
        Invoke-WritingControl 'WritingIdeas'
        Wait-InlineResult 'AI starter' { (Get-WritingControl 'WritingStarter0').Current.Name -eq 'Create a brief' } | Out-Null
        Invoke-WritingControl 'WritingStarter0'
        Wait-InlineResult 'editable AI placeholder' {
            $prompt.Current.HasKeyboardFocus -and (Get-Value $prompt) -ceq 'Prepare a brief for [audience].'
        } | Out-Null
        if (Find-WritingControl 'WritingGenerate') { throw 'Unedited starter enabled generation.' }
        Send-WritingKey $prompt 'friends'
        Wait-InlineResult 'replaced AI placeholder' { (Get-Value $prompt) -ceq 'Prepare a brief for friends.' } | Out-Null
        if (Find-WritingControl 'WritingBackToStarters') { throw 'Discarding the starter would lose an edit.' }
        $requests = @(Select-String -LiteralPath $trace -SimpleMatch 'DraftRequested').Count
        foreach ($unfinished in 'Prepare a brief for [audience]. By Friday.', 'Prepare a brief for  .') {
            Set-Value $prompt $unfinished
            Wait-InlineResult 'starter guidance' {
                (Get-WritingControl 'WritingStatus').Current.Name -eq 'Fill in the starter details before generating.'
            } | Out-Null
            Send-WritingKey $prompt '^{ENTER}'
            if ((Find-WritingControl 'WritingGenerate') -or
                @(Select-String -LiteralPath $trace -SimpleMatch 'DraftRequested').Count -ne $requests) {
                throw 'Incomplete AI starter allowed a request.'
            }
        }
        Set-Value $prompt 'Prepare a brief for friends.'
        Get-WritingControl 'WritingGenerate' | Out-Null
        Write-Output 'PASS edited and deleted starter placeholders blocked until filled'
        if ($Desk) {
            Set-Value $prompt 'delay'
            Invoke-WritingControl 'WritingGenerate'
            Invoke-WritingControl 'WritingStop'
            Invoke-WritingControl 'WritingClose'
            Invoke-WritingControl 'DeskWritingDot'
            $prompt = Get-WritingControl 'WritingPrompt'
            Start-Sleep -Milliseconds 1700
            if ((Get-Value $prompt) -ne '' -or (Find-WritingControl 'WritingPreview') -or
                (Get-WritingControl 'WritingStarter0').Current.Name -eq 'Create a brief') {
                throw 'Discarded session content appeared in the new writing prompt.'
            }
            Write-Output 'PASS late response, starter reset and empty new session'
        }
        $longBrief = 'x' * 1040
        Set-Value $prompt $longBrief
        Wait-InlineResult 'length warning' { (Get-WritingControl 'WritingBudget').Current.Name -like 'Shorten by*' } | Out-Null
        if ((Get-Value $prompt) -cne $longBrief -or (Find-WritingControl 'WritingGenerate')) { throw 'Long brief was changed or allowed to submit.' }
        $failures = [ordered]@{timeout='timed out';rate_limited='Try again in 42 seconds';chatgpt_sign_in='Check your account'
            sensitive_passage='sensitive details';stale_result='get a draft'}
        foreach ($key in $failures.Keys) {
            Set-Value $prompt $key
            Wait-InlineResult 'previous error cleared on edit' {
                !$((Find-WritingControl 'WritingStatus').Current.Name)
            } | Out-Null
            Invoke-WritingControl 'WritingGenerate'
            Wait-InlineResult "handled $key" { (Get-WritingControl 'WritingStatus').Current.Name -like "*$($failures[$key])*" } | Out-Null
            if ((Get-Value $prompt) -ne $key -or (Find-WritingControl 'WritingInsert')) { throw 'Failed request changed the prompt or allowed insertion.' }
        }
        Write-Output 'PASS timeout, service limit, authentication, sensitive content and mismatched response recovery'
        Set-Value $prompt 'delay'
        Invoke-WritingControl 'WritingGenerate'
        Invoke-WritingControl 'WritingStop'
        Set-Value $prompt 'a reading app'
        Send-WritingKey $prompt '^{ENTER}'
        $preview = Get-WritingControl 'WritingPreview'
        Wait-InlineResult 'initial generated text' { (Get-Value $preview) -eq 'Open the book and keep reading.' } | Out-Null
        Set-Value $preview 'My edited text.'
        Invoke-WritingControl 'WritingShorter'
        Wait-InlineResult 'shorter draft' { (Get-Value (Get-WritingControl 'WritingPreview')) -eq 'Keep reading.' } | Out-Null
        Invoke-WritingControl 'WritingPrevious'
        Start-Sleep -Milliseconds 1700
        if ((Get-Value (Get-WritingControl 'WritingPreview')) -ne 'My edited text.') { throw 'A late request or revision lost a manual edit.' }
        $changes = Get-WritingControl 'WritingChanges'
        Set-Value $changes 'Make this warmer'
        Send-WritingKey $changes '^{ENTER}'
        Wait-InlineResult 'custom revision from edited text' { (Get-Value (Get-WritingControl 'WritingPreview')) -eq 'Enjoy the book!' } | Out-Null
        $preview = Get-WritingControl 'WritingPreview'
        Write-Output 'PASS prompt budget, simulated AI starters, cancellation, Ctrl+Enter generation, custom revisions and restoring edits'
    } else {
        Invoke-WritingControl 'WritingStarter0'
        Wait-InlineResult 'editable starter' { (Get-Value $prompt).Length -gt 0 } | Out-Null
        $seed = Get-Value $prompt
        Invoke-WritingControl 'WritingConnect'
        Wait-InlineResult 'temporary draft warning' { (Get-WritingControl 'WritingStatus').Current.Name -like 'Resume from Connections*' } | Out-Null
        if ((Get-Value $prompt) -ne $seed) { throw 'Opening Connections discarded the brief.' }
        if ($ResumeConnections) {
            Invoke-WritingControl 'WritingManual'
            Set-Value (Get-WritingControl 'WritingPreview') 'Remember this preview.'
            Invoke-WritingControl 'WritingEdit'
            Set-Value (Get-WritingControl 'WritingPrompt') 'Remember this prompt.'
            Invoke-WritingControl 'WritingConnect'
            Wait-InlineResult 'keep confirmation' { (Get-WritingControl 'WritingConnect').Current.Name -eq 'Keep draft and continue' } | Out-Null
            Invoke-WritingControl 'WritingConnect'
            if ($LockWhilePaused) {
                Get-WritingControl 'ResumeWriting' | Out-Null
                if ($LiveLock) {
                    Wait-LiveSessionChange
                } else {
                    Invoke-SimulatedSessionChange
                }
                if ($assistant.HasExited) { throw 'TypeOn exited during session change.' }
                if (Find-WritingControl 'ResumeWriting') { throw 'Paused writing survived session lock.' }
                $kind = if ($LiveLock) { 'live Windows' } else { 'simulated' }
                Write-Output "PASS $kind session lock removed the paused writing session"
                return
            }
            Invoke-WritingControl 'ResumeWriting'
            Wait-InlineResult 'restored prompt' { (Get-Value (Get-WritingControl 'WritingPrompt')) -eq 'Remember this prompt.' } | Out-Null
            Invoke-WritingControl 'WritingManual'
            if ((Get-Value (Get-WritingControl 'WritingPreview')) -ne 'Remember this preview.' -or
                (Find-WritingControl 'WritingInsert') -or !(Find-WritingControl 'WritingCopy')) {
                throw 'Lost the preview or restored stale write permission.'
            }
            Write-Output 'PASS Connections round trip preserved prompt and preview without write permission'
            return
        }
        Write-Output 'PASS opening the writing prompt and choosing an editable starter'
        Invoke-WritingControl 'WritingManual'
        $preview = Get-WritingControl 'WritingPreview'
    }
    $text = "A synthetic first line." + [Environment]::NewLine + "An edited second line."
    if ($Rtl) {
        # Arabic and Hebrew in logical order, independent of PowerShell 5's source encoding.
        $text = (-join [char[]](0x645,0x631,0x62d,0x628,0x627)) + ' TypeOn 123' + [Environment]::NewLine +
            (-join [char[]](0x5e9,0x5dc,0x5d5,0x5dd)) + ' 42.'
    }
    Set-Value $preview $text
    if ($CopyOnly -or $Standalone) {
        if ((Find-WritingControl 'WritingInsert') -or !(Find-WritingControl 'WritingCopy')) { throw 'Expected only Copy.' }
        Invoke-WritingControl 'WritingClose'
        if ((Get-Value $field) -ne '') { throw 'The copy-only app was edited.' }
        Write-Output 'PASS copy-only app can draft without inserting'
    } elseif ($Stale) {
        Set-Value $field 'Existing change'
        Start-Sleep -Milliseconds 500
        if (Find-WritingControl 'WritingInsert') { Invoke-WritingControl 'WritingInsert' }
        Start-Sleep -Milliseconds 500
        if ((Get-Value $field) -ne 'Existing change') { throw 'The stale destination was overwritten.' }
        if (!(Find-WritingControl 'WritingCopy')) { throw 'The detached draft was lost.' }
        Write-Output 'PASS stale destination refused, copy remains available'
    } else {
        Invoke-WritingControl 'WritingInsert'
        Wait-InlineResult 'exact multiline draft' {
            [string]::Equals(((Get-Value $field) -replace '\r\n?', "`n"), ($text -replace '\r\n?', "`n"), [StringComparison]::Ordinal)
        } | Out-Null
        Wait-InlineResult 'focus restored' { $field.Current.HasKeyboardFocus } | Out-Null
        if ($Desk) { Invoke-WritingControl 'UndoDraft' }
        else { [InlineProbe]::Undo($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle) }
        Wait-InlineResult 'one-step Undo' { (Get-Value $field) -eq '' } | Out-Null
        for ($cycle = 2; $cycle -le $DeskInsertCycles; $cycle++) {
            Invoke-WritingControl 'DeskWritingDot'
            Invoke-WritingControl 'WritingManual'
            $preview = Get-WritingControl 'WritingPreview'
            if ((Get-Value $preview) -ne '') { throw 'A previous preview was retained.' }
            $next = "Synthetic cycle $cycle." + [Environment]::NewLine + "An edited second line."
            Set-Value $preview $next
            Invoke-WritingControl 'WritingInsert'
            Wait-InlineResult "exact draft and focus $cycle" {
                $field.Current.HasKeyboardFocus -and ((Get-Value $field) -replace '\r\n?', "`n") -ceq ($next -replace '\r\n?', "`n")
            } | Out-Null
            Invoke-WritingControl 'UndoDraft'
            Wait-InlineResult "single Undo $cycle" { (Get-Value $field) -eq '' } | Out-Null
            if ($cycle % 10 -eq 0) { Write-Output "Verified $cycle insertions and single Undos." }
        }
        Write-Output 'PASS exact multiline insertion, focus return and single-step Undo'
    }
    if ((!$SimulatedProvider -and (Select-String -LiteralPath $trace -Pattern 'DraftRequested' -Quiet)) -or
        (Select-String -LiteralPath $trace -Pattern 'synthetic first|edited second' -Quiet)) { throw 'Unexpected request or text in trace.' }
} catch {
    if ($assistant -and !$assistant.HasExited) {
        $owned = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $assistant.Id)
        foreach ($window in [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $owned)) {
            foreach ($child in $window.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition)) {
                $state = $child.Current
                if ($state.AutomationId -match '^(Writing|LauncherDraft|FreeDraft|OpenWriting|GuidedWriting)') {
                    "$($state.AutomationId) enabled=$($state.IsEnabled) offscreen=$($state.IsOffscreen) bounds=$($state.BoundingRectangle)" |
                        Add-Content "$folder\controls.txt"
                }
            }
        }
    }
    throw
} finally {
    if ($listener) { try { $listener.Dispose() } catch { Write-Warning 'Listener detached with the writer.' } }
    if ($restore) { [void][InlineProbe]::SetCursorPos($cursor.X, $cursor.Y) }
    foreach ($proc in $fixture,$assistant) {
        if ($proc -and !$proc.HasExited) { $proc.Kill(); $proc.WaitForExit() }
    }
    [void][InlineProbe]::SetThreadDpiAwarenessContext($dpi)
}
