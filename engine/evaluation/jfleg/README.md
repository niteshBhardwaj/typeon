# Independent sentence checks for TypeOn

This standalone Node.js tool measures how often TypeOn's first-choice spelling, grammar and punctuation edits bring English sentences closer to human revisions. It leaves the TypeOn checkout unchanged and works offline. It includes no TypeOn binaries, credentials or third-party sentences.

## Full English evaluation on 16 December 2026

Used [JFLEG revision ee06ff8](https://github.com/keisks/jfleg/tree/ee06ff806a208aba815ac45313f4e750a48330a5) with the original source and all four references. Release checker SHA-256 was `94db75054beeb2fa204333518e4975bfa897bbffecf907536b741b34ad628539`. Earlier sample checks reused part of development. No tuning was performed during this evaluation.

| Split | Mode | Sentences | Changed | Closer | Farther | Changed at equal distance | Exact before | Exact after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Development | Auto | 754 | 243 | 167 | 55 | 21 | 216 | 215 |
| Development | US English | 754 | 244 | 168 | 55 | 21 | 216 | 216 |
| Test | Auto | 747 | 251 | 202 | 29 | 20 | 182 | 219 |
| Test | US English | 747 | 252 | 202 | 30 | 20 | 182 | 219 |

In automatic mode the test run gained 39 exact matches and lost two. All 32 sentences left unchanged by every test reference stayed intact. The distance measure compares each sentence to its closest reference by Unicode code point. A different valid phrasing can score worse. These figures cover first-choice correctness edits only and cannot establish clarity quality or support unattended replacement.

## Run the tests

Use Node.js 22 or 24. No npm install is needed. From this directory, run `node --test evaluate.test.mjs`. The tests exercise the evaluator with synthetic data and a test adapter. They do not score TypeOn.

## Run an evaluation

1. Use the intended TypeOn checkout. Build its release checker with `./apps/browser/build.ps1 -Offline` from the repository root when dependencies are cached. The evaluator uses the existing `apps/word/checker.mjs` adapter and release `writing_engine.wasm` under the engine target directory. Use only a trusted local checkout.
2. Obtain the [JFLEG corpus](https://github.com/keisks/jfleg) for a permitted use. Its authors list a [CC BY-NC-SA 4.0 license](https://creativecommons.org/licenses/by-nc-sa/4.0/). The split directory must contain the original .src file and all four .ref0 through .ref3 files. Leave the spellchecked source unused.
3. From the repository root, point the command at the corpus on your machine.

~~~powershell
node engine/evaluation/jfleg/evaluate.mjs --data "C:\datasets\jfleg\dev" --split dev --out evidence/dev-1.json
~~~

Use the development split to investigate problems. Reserve the test split for a frozen build. Change both the directory and split name to test for that run. Use a fresh output filename each time. The program refuses to overwrite a file. It prints a report to standard output if no destination is specified.

## Read the report

- **auto** uses automatic language detection. **defaultEnUS** sets the en-US locale and omits the language override, matching the existing English evaluation.
- **exactBefore** counts original sentences that already match any human reference. **exactAfter** counts matches after one batch of top choices. **newExact** and **lostExact** separate improvements from regressions. Equivalent corrections at different spans count equally.
- **consensusUnchanged** counts sentences every selected reference preserved. **changedConsensusUnchanged** highlights possible overcorrections in that subset.
- **closer**, **farther** and **changedAtEqualDistance** partition changed sentences by their Unicode code-point edit distance to the closest reference. **fartherLines** identifies one-based rows for review. A different valid rewrite can be farther from the references, so review those results manually.
- Keep the raw file hashes with the report. Never compare two engine runs on different reference files. The report contains aggregate counts, hashes and row numbers. It omits source text, suggested wording and account details.

The runner normalizes token spacing around common punctuation and contractions before checking. It does not measure correction of arbitrary input spacing. It validates edit ranges in UTF-16 and rejects stale or overlapping edits. Optional style changes are skipped. This diagnostic is separate from both the existing exact-span evaluation and the published GLEU metric.

Corpus credit goes to Courtney Napoles, Keisuke Sakaguchi and Joel Tetreault, [JFLEG: A Fluency Corpus and Benchmark for Grammatical Error Correction](https://aclanthology.org/E17-2037/), EACL 2017.

## December 2026 evaluation

The development inputs came from [dev.src](https://github.com/keisks/jfleg/blob/master/dev/dev.src). Available reference sentences came from the [JHU dataset viewer](https://huggingface.co/datasets/jhu-clsp/jfleg/viewer/default/validation) on pages 0, 2, 3 and 7. Source text had to match the same one-based line after whitespace normalization. No truncated reference was scored.

The diagnostic set contains 132 rows with all four references visible. We reviewed those outcomes to improve the spelling rules. The second set contains 172 distinct inputs with the first two complete references available, excluding diagnostic inputs and ellipses in the selected references. This second set was scored only after the changes. Viewer truncation favors shorter sentences in the first set. The sets have different reference counts and sentence lengths. Compare before and after within the same set. These results cannot estimate full-corpus accuracy.

| Development sample | Changed | Closer | Farther | Equal distance after a change | Exact matches before → after |
| --- | ---: | ---: | ---: | ---: | ---: |
| Diagnostic before tuning | 27 | 16 | 9 | 2 | 47 → 47 |
| Diagnostic after tuning | 25 | 17 | 5 | 3 | 47 → 49 |
| Separate sample after tuning | 64 | 45 | 14 | 5 | 14 → 16 |
| Diagnostic repeat after grammar updates | 25 | 18 | 5 | 2 | 47 → 49 |
| Separate sample repeat after grammar updates | 64 | 45 | 14 | 5 | 14 → 16 |
| Diagnostic repeat after short reply and spacing updates | 25 | 18 | 5 | 2 | 47 → 49 |
| Separate sample repeat after short reply and spacing updates | 65 | 46 | 14 | 5 | 14 → 16 |

The repeats reused the same inputs as regression checks. After the grammar updates one additional diagnostic sentence moved closer to a reference. After the short reply and spacing updates one additional sentence in the separate sample moved closer. The number of exact matches stayed the same in both repeats. Total edit distance on the separate sample remained 1,964.

The two language modes gave the same totals and regression line numbers. On the second sample, one of six sentences preserved by both references was changed. Keep edits under user control. See [results.json](results.json) for engine hashes and counts.

Add `--sample diagnostic` or `--sample unseen` to the development command for these fixed line selections. The evaluator checks the normalized content hash in [development-samples.json](development-samples.json) before scoring. A mismatch can indicate that references in the downloaded files differ from the displayed order or punctuation. The complete development and test runs omit this option.
