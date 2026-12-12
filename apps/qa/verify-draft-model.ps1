#requires -Version 7.5
# In-memory checks for the pure editing models. No project build, native
# checker, editor, user profile or test framework is involved.
$ErrorActionPreference = 'Stop'
$engine = Join-Path $PSScriptRoot '../windows/WritingAssistant.Engine'
$usings = @('using System;', 'using System.Collections.Generic;', 'using System.Linq;')
$members = foreach ($name in 'CheckerClient', 'DraftReview', 'DocumentReview', 'DraftCorrection') {
    $source = [IO.File]::ReadAllText((Join-Path $engine "$name.cs"))
    $tree = [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText($source)
    foreach ($diagnostic in $tree.GetDiagnostics()) {
        if ($diagnostic.Severity -eq 'Error') { throw $diagnostic.ToString() }
    }
    $root = $tree.GetRoot()
    $types = $root.Members[0].Members
    if ($name -eq 'CheckerClient') {
        # Only the data record crosses the managed/native boundary here.
        ($types | Where-Object { $_.Identifier.ValueText -eq 'Suggestion' }).ToString()
    } else {
        $usings += $root.Usings | ForEach-Object { $_.ToString() }
        $types | ForEach-Object { $_.ToString() }
    }
}
$checks = @'
public static class OfflineReviewChecks
{
    public static int Run()
    {
        int checks = 0;
        var failures = new HashSet<string>();
        void Require(bool ok, string message)
        {
            if (!ok) failures.Add(message);
            checks++;
        }

        string[] choices = ["", "a lot", "many", "📝", "Cafe\u0301", "👩🏽‍💻"];
        const string text = "😀 alot\r\nalot alot! alot";
        var starts = Regex.Matches(text, "alot").Select(m => m.Index).ToArray();
        Suggestion At(int start) => new($"typo:{start}", "typo", "spelling", "local",
            start, start + 4, "alot", choices, "Example");
        var words = starts.Select(At).ToArray();
        foreach (var left in choices)
        foreach (var right in choices)
        foreach (var reverse in new[] { false, true })
        {
            var state = new DraftReview();
            state.Choose(words[0], left);
            state.Choose(words[2], right);
            state.Choose(words[1], right);
            state.Choose(words[3], left);
            state.Dismiss(words[reverse ? 3 : 1]);
            state.Dismiss(words[reverse ? 1 : 3]);
            Require(state.Apply(text, [words[0], words[1]]) is null, "Hidden edit");
            Require(state.Apply(text, [words[0], words[0]]) is null, "Overlap");
            Require(state.DismissalCount == 2, "Rejected batch lost decisions");

            var expected = $"😀 {left}\r\nalot {right}! alot";
            Require(state.Apply(text, [words[2], words[0]]) == expected, "Batch wording");
            var plan = DocumentReview.PlanReplacement(text, [
                words[2] with { Replacements = [right] }, words[0] with { Replacements = [left] }]);
            Require(plan is {} p && text[..p.Start] + p.Text + text[p.End..] == expected, "Document plan");
            var remaining = Regex.Matches(expected, "alot").Select(m => At(m.Index) with {
                Replacements = choices.Reverse().ToArray()
            }).ToArray();
            state.Reconcile(remaining);
            Require(remaining.All(item => !state.Includes(item, "all")), "Dismissals moved");
            Require(state.UndoDismissal(remaining) == remaining[reverse ? 0 : 1], "Undo order");
            state.RestoreDismissed();
            Require(state.Apply(expected, remaining) == $"😀 {left}\r\n{right} {right}! {left}", "Restored choices");
        }

        var partial = words[0] with { Start = 0, End = 1, Original = text[..1] };
        Require(new DraftReview().Apply(text, [partial]) is null, "Split draft emoji");
        Require(DocumentReview.PlanReplacement(text, [partial]) is null, "Split document emoji");
        Require(DocumentReview.Locate(text, [partial]).Findings.Length == 0, "Split emoji in findings");
        foreach (var bad in new[] { "\ud800", "\udc00", "\ud800x", "ok\0bad" })
        {
            var item = words[0] with { Replacements = [bad] };
            Require(new DraftReview().Apply(text, [item]) is null, "Invalid draft replacement");
            Require(DocumentReview.PlanReplacement(text, [item]) is null, "Invalid document replacement");
            Require(DocumentReview.Locate(text, [item]).Findings.Length == 0, "Invalid replacement in findings");
            Require(DraftCorrection.Create(4, text, [bad], false).Length == 0, "Invalid preview");
        }
        var proposal = DraftCorrection.Create(4, text, ["📝\nNew", "📝\r\nNew"], false).Single();
        Require(proposal.Replacement == "📝\r\nNew" && proposal.CanApply(4, text), "Newlines or duplicates");
        Require(!proposal.CanApply(5, text) && !proposal.CanApply(4, text + "!"), "Stale preview");
        Require(!DraftCorrection.Create(4, text, ["New"], true).Single().CanApply(4, text), "Redacted preview");
        if (failures.Count != 0) throw new InvalidOperationException(string.Join(", ", failures));
        return checks;
    }
}
'@
$code = @('#nullable enable', ($usings | Sort-Object -Unique), 'namespace WritingAssistant.Engine;', $members, $checks) |
    ForEach-Object { $_ }
Add-Type -TypeDefinition ($code -join [Environment]::NewLine)
$count = [WritingAssistant.Engine.OfflineReviewChecks]::Run()
Write-Output "Passed $count in-memory draft and document model assertions."
