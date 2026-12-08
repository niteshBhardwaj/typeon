import { createHash } from "node:crypto";
import { readFile } from "node:fs/promises";
import { openChecker } from "../../apps/word/checker.mjs";

const checker = await openChecker(await readFile(new URL("../target/wasm32-unknown-unknown/release/writing_engine.wasm", import.meta.url)));
const corpus = await readFile(new URL("../../fixtures/delivery-review.jsonl", import.meta.url));
const cases = corpus.toString("utf8").trim().split(/\r?\n/).map(line => JSON.parse(line));
const controls = ["Direct", "Urgent", "Appreciative", "Delivery rewrite", "Impact note"];
const metrics = {};
const results = [];
for (const [index, sample] of cases.entries()) {
  const analysis = checker({
    schemaVersion: 1, editorId: "delivery-evaluation", paragraphId: sample.id, revision: index + 1,
    locale: sample.locale ?? "en-US", text: sample.text, preferencesVersion: 1,
    preferences: { tone: sample.toneEnabled ?? true, impact: sample.impactEnabled ?? false },
  });
  const labels = (analysis.tones ?? []).map(item => item.label);
  const rewrites = analysis.suggestions.filter(item => item.category === "delivery").map(item => {
    if (sample.text.slice(item.start, item.end) !== item.original) throw new Error(`Invalid span in ${sample.id}`);
    return { original: item.original, replacement: item.replacements[0], start: item.start, end: item.end };
  });
  const impact = analysis.impact?.title === "Lead with the request";
  const rewriteMatch = sample.rewrite ? rewrites.length === 1 && rewrites[0].original === sample.rewrite.original
    && rewrites[0].replacement === sample.rewrite.replacement : rewrites.length === 0;
  const passed = JSON.stringify(labels) === JSON.stringify(sample.labels) && rewriteMatch && impact === !!sample.impact;
  const table = metrics[sample.split] ??= Object.fromEntries(controls.map(name => [name, { tp: 0, fp: 0, fn: 0, tn: 0 }]));
  const expected = [...sample.labels, ...(sample.rewrite ? ["Delivery rewrite"] : []), ...(sample.impact ? ["Impact note"] : [])];
  const actual = [...labels, ...(rewrites.length ? ["Delivery rewrite"] : []), ...(impact ? ["Impact note"] : [])];
  for (const name of controls) {
    const hasExpected = expected.includes(name);
    const hasActual = actual.includes(name);
    table[name][hasExpected ? hasActual ? "tp" : "fn" : hasActual ? "fp" : "tn"]++;
  }
  results.push({ ...sample, characters: [...sample.text.trim()].length, actual: { labels, rewrites, impact }, passed });
}

console.log(JSON.stringify({ corpusSha256: createHash("sha256").update(corpus).digest("hex"),
  cases: results.length, passed: results.filter(row => row.passed).length, metrics, results }, null, 2));
if (results.some(row => !row.passed)) process.exitCode = 1;
