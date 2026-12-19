param([switch]$Unicode)
# Native Word range contract check. The Office.js pane is not loaded here.
$ErrorActionPreference = 'Stop'
if (Get-Process WINWORD -ErrorAction SilentlyContinue) { throw 'Close Word before running this test.' }
$prefix = if ($Unicode) { [char]::ConvertFromUtf32(0x1f600) + ' ' } else { '' }
$sample = $prefix + 'We was ready. We was ready.'
$first = $sample.IndexOf('was', [StringComparison]::Ordinal)
$second = $sample.LastIndexOf('was', [StringComparison]::Ordinal)
$expected = $sample.Remove($second, 3).Insert($second, 'were')
Push-Location (Join-Path $PSScriptRoot '../../word/dist')
try {
    $result = @'
import { openChecker } from "./checker.mjs";
import { readFile } from "node:fs/promises";
const check = await openChecker(await readFile("writing_engine.wasm"));
const { suggestions } = check({schemaVersion: 1, editorId: "word-fixture", paragraphId: "1",
  revision: 1, locale: "en-US", text: process.argv[2], preferencesVersion: 1});
console.log(JSON.stringify(suggestions.filter(item => item.original === "was")));
'@ | node --input-type=module - $sample
    if ($LASTEXITCODE) { throw 'The packaged checker failed.' }
    $items = $result | ConvertFrom-Json
} finally { Pop-Location }
if ($items.Count -ne 2 -or $items[0].start -ne $first -or $items[1].start -ne $second -or $items[1].end -ne ($second + 3) -or
    $items[1].replacements[0] -cne 'were') { throw 'Expected two exact agreement suggestions.' }
$word = $draft = $null
$owned = $false
try {
    $word = New-Object -ComObject Word.Application
    if ($word.Documents.Count) { throw 'Unexpected existing Word document.' }
    $owned = $true
    $draft = $word.Documents.Add()
    $draft.TrackRevisions = $false
    $draft.Content.Text = $sample
    $draft.Range($second, ($second + 3)).Bold = -1
    $draft.Range($first, ($first + 3)).Bold = 0
    foreach ($track in $false, $true) {
        $draft.TrackRevisions = $track
        $target = $draft.Range($items[1].start, $items[1].end)
        if ($draft.Path -or $target.Text -cne 'was' -or $draft.Content.Text -cne ($sample + [char]13)) {
            throw 'Unexpected fixture before replacement.'
        }
        $target.Text = $items[1].replacements[0]
        if ($track) {
            $insertions = @($draft.Revisions | Where-Object { $_.Type -eq 1 })
            if ($insertions.Count -ne 1 -or $insertions[0].Range.Bold -ne -1 -or
                $draft.Range($first, ($first + 3)).Bold -ne 0) {
                throw 'Tracked replacement did not preserve the independent formatting.'
            }
            $changes = @($draft.Revisions | ForEach-Object { "$($_.Type) $($_.Range.Text)" })
            if ($changes -cnotcontains '1 were' -or $changes -cnotcontains '2 was') {
                throw 'Missing tracked insertion or deletion.'
            }
        } elseif ($draft.Content.Text -cne ($expected + [char]13) -or
            $draft.Range($second, ($second + 4)).Bold -ne -1 -or $draft.Range($first, ($first + 3)).Bold -ne 0) {
            throw 'Unexpected replacement or formatting.'
        }
        if (!$draft.Undo(1) -or $draft.Revisions.Count -or $draft.Content.Text -cne ($sample + [char]13) -or
            $draft.Range($second, ($second + 3)).Bold -ne -1 -or $draft.Range($first, ($first + 3)).Bold -ne 0) {
            throw 'A single Undo did not restore text, revisions and formatting.'
        }
        Write-Output "PASS Word $($word.Build) second occurrence (Unicode=$Unicode), formatting and native Undo with Track Changes = $track"
    }
} finally {
    if ($draft -and !$draft.Path) { $draft.Close(0) }
    if ($owned -and !$word.Documents.Count) { $word.Quit() }
}
