# English correctness evaluation

The English pack shares one checker across the Windows DLL, Word add-in,
and browser companion. It checks spelling with a bundled lexicon, simple
agreement, articles, some repeated words and modal phrases, and common
punctuation, spacing and casing. The checker returns non-overlapping UTF-16
ranges and up to four ranked spelling alternatives.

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

The corpus is original and synthetic. It was frozen before the first
evaluation and the pack was left unchanged after scoring. The reported
rates describe this corpus. See the [evaluation report](../../evidence/TASK-19-english.txt)
for the observed mistakes and gaps.

## Bundled word list

`engine/crates/checker/lexicon/english.tsv` was derived from the
[SCOWL 2020.12.07 release](https://sourceforge.net/projects/wordlist/files/SCOWL/2020.12.07/).
The generator verifies the source archive's SHA-256 and preserves its
[license, copyright and source notices](../crates/checker/lexicon/scowl-license.txt).
Run `python engine/crates/checker/lexicon/generate.py <archive>` to
reproduce the file. The lexicon accepts common regional forms. The
current checker ranks with SCOWL tiers and one-edit similarity.
