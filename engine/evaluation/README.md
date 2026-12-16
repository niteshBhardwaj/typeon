# English correctness evaluation

For automatic language selection across 15 languages, see the
[parallel text audit](parallel-controls.md). For clarity suggestions, see
[the simplification comparison](#clarity-suggestions-on-public-text).

The English pack shares one checker across the Windows DLL, Word add-in,
and browser companion. It checks spelling with a bundled lexicon, simple
agreement, articles, some repeated words and modal phrases, and common
punctuation, spacing and casing. The checker returns non-overlapping UTF-16
ranges and up to four ranked spelling alternatives.

## Clarity suggestions on public text

Use the original and ten simplified versions of each split in the
[ASSET dataset](https://github.com/facebookresearch/asset/tree/9d659040d0d8942dbc4cd65cf357563b43fd9ab4/dataset).
Run `node engine/evaluation/clarity-controls.mjs <dataset-directory>` after building
the release Wasm checker. The script reads local files and prints aggregate counts.
It applies only first-choice clarity edits in automatic mode and measures Unicode
edit distance to the closest of the ten references before and after editing.

On 16 December 2026, checker `8222d265a55b` changed one of 359 test sentences.
That sentence moved farther from the closest reference. Of 2,000 validation
sentences, three moved closer, one was tied and the remainder did not change.
None of the changed outputs exactly matched a reference. Only five sentences
triggered suggestions. This demonstrates limited coverage on these texts and
does not measure human preference or preservation of meaning.

The follow-up run with checker `a66308afd78b` and 22 additional phrase rules
changed three test sentences, all farther from the nearest reference. Seven
validation sentences changed. Four moved closer, one tied and two moved
farther. One validation output matched a reference exactly. These are repeats
on the same inputs. More suggestions do not establish improved accuracy.

## Reproduce the evaluation

From the repository root, run the following with the Rust Wasm target and
Node.js installed.

```powershell
cargo build --manifest-path engine/Cargo.toml -p checker-ffi --target wasm32-unknown-unknown --release --locked
node engine/evaluation/english.mjs
```

The evaluator reads `fixtures/english-heldout.jsonl` and writes
`evidence/TASK-19-evaluation.json`. Supply a different output path as the
first argument to reuse the evaluator without replacing the saved report.

Each gold label identifies an exact occurrence and the intended replacement.
Detection precision and recall use the category and UTF-16 span. Ranking
metrics additionally require the intended replacement at the first or any
returned rank. Controls track false positives in original clean prose,
proper-name passages, and technical text.

The separate `wording` result compares each passage containing errors after
applying all first-choice spelling, grammar and punctuation edits with the
text produced by all reference edits. A smaller edit can give the same
sentence, as when replacing “of” with “have” in “could of taken”. Such cases
appear in `equivalentEdits`. The strict scores still require the labeled
range and category. The report lists both sentences for remaining differences.

The original synthetic corpus was frozen before the first evaluation.
Both synthetic sets have informed subsequent development. These scores
measure regression on those examples. See the [original evaluation report](../../evidence/TASK-19-english.txt)
for the initial mistakes and gaps.

## Compare native and WebAssembly responses offline

With the dependencies cached, build the release Wasm checker and run the
opt-in Rust test from the repository root.

```powershell
cargo build --manifest-path engine/Cargo.toml -p checker-ffi --target wasm32-unknown-unknown --release --locked --offline
cargo test --manifest-path engine/Cargo.toml -p checker-ffi --offline --locked --lib tests::matches_release_wasm -- --exact --ignored --nocapture
```

The test invokes Node.js to run local fixtures through the Word WebAssembly
adapter. It replays each request through the native Rust C interface in the
test process and compares the complete JSON responses, including replacement
order, UTF-16 ranges, occurrence IDs, explanations, language, tone, impact
and style guide results. The fixture runner also checks the returned spans
against the original text and checks for duplicate or unchanged alternatives.

This comparison measures agreement. Use the individual evaluations to check
correctness. Run `node apps/qa/verify-packages.mjs` after rebuilding the
companion packages to verify their checker hashes and exercise their edits.
The native test does not load the installed Windows DLL or launch an editor.

## Bundled word list

`engine/crates/checker/lexicon/english.tsv` was derived from the
[SCOWL 2020.12.07 release](https://sourceforge.net/projects/wordlist/files/SCOWL/2020.12.07/).
The generator verifies the source archive's SHA-256 and preserves its
[license, copyright and source notices](../crates/checker/lexicon/scowl-license.txt).
Run `python engine/crates/checker/lexicon/generate.py <archive>` to
reproduce the file. The lexicon accepts common regional forms. The
current checker ranks with SCOWL tiers and one-edit similarity.

## Regression and latency checks

The original English evaluation predates the contextual rules. Its error analysis informed subsequent work, so the same passages now serve as a regression set. The scoring rules and gold labels are unchanged. Use an independent sample to estimate generalization.

Run `node --test engine/evaluation/inputs.test.mjs` to check dictionary order and region alignment, the everyday fixture and the labeled ranges in both English datasets. This works without a compiled checker. Measuring correction accuracy still requires running the evaluation against a release build.

After the release Wasm build, run `node engine/evaluation/latency.mjs` for the median and p95 over 21 checks per scenario following a warm-up. This includes serialization and decoding. Compare timings on the same machine, with the same Node runtime. The script verifies stable counts and the revision on each pass. Two guide scenarios exercise overlapping terms after emoji and alternating English and French sentences. The warm-up checks the 128-term limit, preferred wording and UTF-16 ranges.

Candidate reuse is scoped to a single English passage. The engine prioritizes contextual and grammatical edits, then spelling, then standalone punctuation. Sentence-initial spelling candidates include casing where appropriate. Overlapping style edits yield to correctness edits.

## Style review

Run `node engine/evaluation/style.mjs` against the release Wasm. The strict `matched` count requires the expected style rule family and the expected first-choice sentence. The additional `wordingMatched` count includes a first choice from any category that produces the expected sentence in one edit. Inspect `wordingRule` for the rule responsible. The additional count leaves category misses and false positives unchanged.

## Review complete sentences

Use [the JFLEG evaluator](jfleg/README.md) to compare first choices with independent human revisions. Whole-sentence comparison gives equivalent corrections the same credit even if the checker edits a narrower span. The original English test remains strict about UTF-16 offsets. Pass `--transfer --auto` to `english.mjs` for the additional 80 synthetic passages in automatic mode. Run without `--auto` to compare the en-US default. Both synthetic sets have informed development.

## Correspondence checks

After the offline Wasm build, run `node engine/evaluation/multilingual.mjs --correspondence` from the repository root. The default multilingual suite remains separate. Both correspondence files also participate in the native and Wasm comparison above.

The 40 examples in `fixtures/correspondence-review.jsonl` cover English, Spanish, French, German and Portuguese. They informed changes to question grammar, agreement and automatic language detection. The first baseline matched 33 cases. We corrected two labels to use the existing edit conventions for whole-sentence clarity and verb-only Spanish agreement. With those labels the baseline matched 34 cases. The final engine matched 40. The 30 examples in `fixtures/correspondence-followup.jsonl` were written after those changes and matched on their first run.

The checks require the detected language and the ordered category, original text and first replacement of every suggestion to match. The correspondence cases also check the edited text and rerun it to catch repeated or conflicting suggestions. Keep each original label unambiguous within its sentence. These are synthetic regression examples and cannot establish accuracy on independent writing.
