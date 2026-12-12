// Run after a release Wasm build. Compare the same machine and runtime across revisions.
import { readFile } from "node:fs/promises";
import { openChecker } from "../../apps/word/checker.mjs";
import assert from "node:assert/strict";
const { alpha } = JSON.parse(await readFile(new URL("../../fixtures/style-guides/task-39.json", import.meta.url)));
const guide = { organization: "example", group: "writing", version: 1, pack: alpha };
const check = await openChecker(await readFile(new URL(
  "../target/wasm32-unknown-unknown/release/writing_engine.wasm", import.meta.url)));
for (const [label, text, options] of [
  ["paragraph", "Please send teh revised notes. We was ready."],
  ["repeated typos", "Please check teh adress and teh reciept. ".repeat(160)],
  ["mixed edits", "We was ready in order to leave. In order to save time, call us. ".repeat(360)],
  ["clean", "We sent the report on Monday. ".repeat(900)],
  ["guide with overlaps", "😀 We sent the onboarding package. ".repeat(800), { organizationGuide: guide }],
  ["mixed languages", "We sent the package. Nous sommes prêts. ".repeat(500),
    { organizationGuide: guide, languageMode: "auto" }],
]) {
  const run = revision => check({schemaVersion:1, editorId:"bench", paragraphId:label,
    revision, locale:"en-US", text, preferencesVersion:1, ...options});
  const initial = run(0);
  if (options?.organizationGuide) {
    const terms = initial.suggestions.filter(item => item.source === "organization");
    assert.equal(terms.length, 128);
    for (const item of terms) {
      assert.equal(text.slice(item.start, item.end), item.original);
      assert.equal(item.replacements[0], options.languageMode ? "packet" : "welcome kit");
    }
  }
  const count = initial.suggestions.length;
  const samples = [];
  for (let i=1; i<=21; i++) {
    const start = performance.now();
    const result = run(i);
    samples.push(performance.now() - start);
    assert.equal(result.suggestions.length, count);
    assert.equal(result.revision, i);
  }
  samples.sort((a,b) => a-b);
  console.log(label, text.length, count, "edits, median", samples[10].toFixed(2), "ms, p95", samples[19].toFixed(2), "ms");
}
