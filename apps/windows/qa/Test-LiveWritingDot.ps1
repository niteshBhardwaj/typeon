param(
    [Parameter(Mandatory)][ValidateSet('chrome','msedge','notepad','T3 Code (Beta)')][string]$Editor,
    [ValidateRange(3,120)][int]$TimeoutSeconds = 30,
    [switch]$WaitForWriter,
    [switch]$ExpectFlow,
    [switch]$RequirePencil
)
# Read-only diagnostic. The tester focuses a blank field. Do not inspect
# the editor's accessibility tree, send input or capture a desktop image.
$ErrorActionPreference = 'Stop'
if ($ExpectFlow -or $RequirePencil) { $WaitForWriter = $true }
. (Join-Path $PSScriptRoot 'ReviewProbe.ps1')
. (Join-Path $PSScriptRoot 'WritingProbe.ps1')
Add-Type -AssemblyName System.Windows.Forms
$running = @(Get-Process WritingAssistant -ErrorAction SilentlyContinue)
if ($running.Count -ne 1) { throw 'Start exactly one TypeOn instance.' }
$assistant = $running[0]
$dpi = [InlineProbe]::SetThreadDpiAwarenessContext([IntPtr](-4))
try {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $observed = 'Editor did not receive focus.'
    $consecutive = 0
    $previous = $null
    $painted = $false
    while ($timer.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        Start-Sleep -Milliseconds 180
        if ($assistant.HasExited) { throw 'TypeOn exited during the check.' }
        if ($painted -or (($ExpectFlow -or $RequirePencil) -and (Find-WritingControl 'WritingPrompt'))) {
            $prompt = Find-WritingControl 'WritingPrompt'
            if (!$prompt) { $consecutive = 0; continue }
            $observed = if (!$prompt.Current.HasKeyboardFocus) {
                'Writer appeared but the prompt lacked keyboard focus.'
            } else { 'Writer appeared but foreground or prompt hit testing was unstable.' }
            if (Test-WritingPromptFront $prompt) {
                if ($RequirePencil -and !(Find-WritingControl 'WritingMarkerSession')) {
                    $observed = 'Writer focused but not confirmed as opened from the external pencil.'
                    $consecutive = 0; continue
                }
                if ($ExpectFlow) {
                    $first = Find-WritingControl 'WritingStarter0'
                    $second = Find-WritingControl 'WritingStarter1'
                    if (!$first -or !$second) {
                        $observed = 'Prompt focused but the two suggestion controls were not both visible.'
                        $consecutive = 0; continue
                    }
                    if ($first.Current.Name -ne 'Describe the video you want' -or
                        $second.Current.Name -ne 'Give a reference or idea') {
                        throw 'Writer opened without the Flow suggestions.'
                    }
                }
                $consecutive++
                $observed = "Only $consecutive consecutive checks passed before the writer disappeared or the check ended."
                if ($consecutive -ge 3) {
                    if ($RequirePencil) { Write-Output 'PASS writer opened from the external pencil' }
                    if ($ExpectFlow) { Write-Output 'PASS both Flow suggestions visible' }
                    Write-Output 'PASS writer prompt focused and unobscured for three consecutive checks.'
                    return
                }
            } else { $consecutive = 0 }
            continue
        }
        $foreground = [InlineProbe]::GetForegroundWindow()
        if (![InlineProbe]::ForegroundMatches($foreground, $Editor)) {
            $consecutive = 0
            continue
        }
        $observed = 'The editor was active but no visible TypeOn writing dot was found.'
        $dot = Find-WritingControl 'ExternalWritingDot'
        if (!$dot) { $consecutive = 0; continue }
        $rect = $dot.Current.BoundingRectangle
        $point = New-Object InlineProbe+Point
        $point.X = $rect.X + $rect.Width / 2
        $point.Y = $rect.Y + $rect.Height / 2
        $observed = 'The writing dot was present but its accent was not consistently visible.'
        if ($previous -ne $rect) { $consecutive = 0 }
        $previous = $rect
        if ((Test-WritingDotPaint $point) -and [InlineProbe]::GetForegroundWindow() -eq $foreground) {
            $consecutive++
            if ($consecutive -ge 3) {
                Write-Output "PASS painted TypeOn writing dot in $Editor for three consecutive checks."
                if (!$WaitForWriter) { return }
                $painted = $true
                $consecutive = 0
                $observed = 'No writer prompt observed after the painted marker.'
            }
        } else { $consecutive = 0 }
    }
    throw $observed
} finally {
    [void][InlineProbe]::SetThreadDpiAwarenessContext($dpi)
}
