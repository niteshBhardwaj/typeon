#requires -Version 7.5
# Exercise only sizing, placement and time calculations with synthetic
# dimensions and clock values. No WinUI or WinForms controls are created.
$ErrorActionPreference = 'Stop'
$windows = Join-Path $PSScriptRoot '../windows'
$parts = foreach ($file in 'WritingAssistant.Badge/LauncherActivity.cs', 'WritingAssistant.Badge/FloatingPlacement.cs',
    'WritingAssistant/WorkspaceLayout.cs') {
    $source = [IO.File]::ReadAllText((Join-Path $windows $file))
    $tree = [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText($source)
    foreach ($diagnostic in $tree.GetDiagnostics()) {
        if ($diagnostic.Severity -eq 'Error') { throw $diagnostic.ToString() }
    }
    $scope = $tree.GetRoot().Members[0]
    "namespace $($scope.Name) {"
    $scope.Members | Where-Object { $_.Identifier.ValueText -ne 'WorkspaceLayout' } | ForEach-Object { $_.ToString() }
    '}'
}
$tests = @'
public static class LayoutChecks
{
    public static int Run()
    {
        int checks = 0;
        void Require(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException(name);
            checks++;
        }
        static TimeSpan Ms(double n) => TimeSpan.FromMilliseconds(n);
        foreach (double scale in new[] { 1d, 1.25, 1.5, 2d, 2.25 })
        {
            double pairWidth = 2 * Math.Ceiling(360 * scale) + 16;
            Require(WorkspaceSizing.PairTools(pairWidth, scale), "Side-by-side writing tools");
            Require(!WorkspaceSizing.PairTools(pairWidth - 1, scale), "Stack before text clips");
        }
        var activity = new LauncherActivity();
        LauncherFrame At(int ms, bool pending = false, bool motion = false, bool pinned = false, bool visible = true) =>
            activity.Frame(Ms(ms), visible, pinned, pending, motion);
        var started = At(0, pending: true);
        Require(started.Busy && started.AnalysisPhase == 0 && started.NextUpdate == TimeSpan.Zero, "Static busy");
        Require(At(25) == new LauncherFrame(0, null, false, TimeSpan.Zero), "Short static check did not retire");
        activity.ObserveEdit(Ms(100));
        Require(At(100).NextUpdate == Ms(1000), "Typing deadline");
        activity.ObserveEdit(Ms(850));
        Require(At(1100).NextUpdate == Ms(750), "Typing extended by a new edit");
        Require(At(1850) == new LauncherFrame(1, null, false, Ms(4500)), "Idle without busy state");
        Require(At(6350).Reveal == 0, "Retract after idle");
        Require(At(6400, pinned: true).NextUpdate == TimeSpan.Zero, "No idle ticks while pinned");
        activity.Reset();
        var frame = At(7000, pending: true, motion: true);
        Require(frame.Busy && frame.NextUpdate == Ms(15), "Animated busy");
        frame = At(7040, motion: true);
        Require(!frame.Busy && frame.AnalysisPhase is > 0 and < 1, "Finish animation without a stale label");
        Require(At(7320, motion: true).AnalysisPhase is null, "End of minimum animation");
        Require(At(7500, motion: true).NextUpdate == TimeSpan.Zero, "Stop at rest");
        double previous = 0;
        for (int t = 8000; t <= 8110; t++)
        {
            var opening = At(t, motion: true, pinned: true);
            Require(opening.Reveal >= previous && opening.Reveal <= 1, "Opening");
            previous = opening.Reveal;
        }
        Require(previous > 0 && previous < 1 && At(8110, motion: true).Reveal == previous, "Continuous reversal");
        for (int t = 8111; t <= 8290; t++)
        {
            var closing = At(t, motion: true);
            Require(closing.Reveal <= previous && closing.Reveal >= 0, "Closing");
            previous = closing.Reveal;
        }
        Require(previous == 0, "Closed");
        At(8400, pending: true, motion: true);
        Require(At(8420, pinned: true) == new LauncherFrame(1, null, false, TimeSpan.Zero), "Disable motion in flight");
        Require(At(8440, pending: true, motion: true, visible: false) == default, "Hidden timer");
        foreach (var scale in new[] { 1, 1.1, 1.25, 1.5, 1.75, 2, 2.25 })
        {
            bool paired = false, together = false, inline = false;
            for (int width = 160; width <= 2000; width++)
            {
                var review = WorkspaceSizing.ReviewColumn(width, scale);
                var shortcut = WorkspaceSizing.ShortcutColumn(width, scale);
                bool stacked = WorkspaceSizing.StackNavigation(width, scale);
                Require(review == 0 ? !paired : review >= 336 * scale && width - review - 18 >= 416 * scale, "Editor");
                Require(shortcut == 0 ? !together : shortcut >= 120 * scale && width - shortcut - 12 >= 220 * scale, "Key");
                Require(stacked ? !inline : width - 84 >= 196 * scale, "Picker");
                paired = review > 0;
                together = shortcut > 0;
                inline = !stacked;
            }
            Require(paired && together && inline, "Wide layout");
        }
        foreach (var work in new[] { new Rectangle(-1440, -120, 1440, 860), new Rectangle(0, 48, 1280, 752),
            new Rectangle(1920, 0, 640, 480), new Rectangle(-200, 0, 200, 120) })
        foreach (var factor in new[] { 1, 1.25, 1.5, 2, 3 })
        foreach (var drag in new[] { -3000, 0, 250, 5000 })
        {
            var size = new Size((int)(52 * factor), (int)(132 * factor));
            var icon = FloatingPlacement.DockedIcon(work, size, size, 15, null, drag);
            var saved = FloatingPlacement.Remember("display", work, icon, 15);
            var restored = FloatingPlacement.DockedIcon(work, size, size, 15, saved);
            Require(icon == restored && work.Contains(icon) && icon.Right == work.Right, "Docking");
            var pane = FloatingPlacement.Workspace(work, new Size((int)(700 * factor), (int)(740 * factor)), saved, 20, false);
            Require(work.Contains(pane), "Workspace bounds");
            Require(work.Contains(FloatingPlacement.Panel(work, icon, new Size(450, 700), 6)), "Popup bounds");
        }
        return checks;
    }
}
'@
$code = @('#nullable enable', 'using System; using System.Drawing; using WritingAssistant; using WritingAssistant.Badge;') + $parts + $tests
Add-Type -TypeDefinition ($code -join [Environment]::NewLine)
$count = [LayoutChecks]::Run()
Write-Output "Passed $count layout, placement and launcher timing assertions."
