import { createHash } from "node:crypto";
import { readFile } from "node:fs/promises";
import { applyEdits, span } from "./labels.mjs";
import { openChecker } from "../../apps/word/checker.mjs";

const wasm = await readFile(new URL("../target/wasm32-unknown-unknown/release/writing_engine.wasm", import.meta.url));
const checker = await openChecker(wasm);
const correspondence = process.argv.includes("--correspondence");
const fixtureFiles = correspondence ? ["correspondence-review.jsonl", "correspondence-followup.jsonl"] :
  ["multilingual-review.jsonl", "multilingual-packs-review.jsonl"];
const corpora = await Promise.all(fixtureFiles.map(file =>
  readFile(new URL("../../fixtures/" + file, import.meta.url))));
const cases = corpora.flatMap(corpus => corpus.toString("utf8").trim().split(/\r?\n/).map(JSON.parse));
if (new Set(cases.map(sample => sample.id)).size !== cases.length) throw new Error("Duplicate multilingual fixture ID.");
const correctness = ["spelling", "grammar", "punctuation"];
const summary = {};
const byCheck = {};
const results = cases.map((sample, index) => {
  const request = {
    schemaVersion: 1, editorId: "multilingual-review", paragraphId: sample.id, revision: index + 1,
    locale: sample.locale ?? "en-US", languageMode: sample.mode ?? "auto", preferencesVersion: 1,
    preferences: sample.preferences, text: sample.text,
  };
  const analysis = checker(request);
  const ids = new Set();
  let previousEnd = 0;
  for (const item of analysis.suggestions) {
    if (item.start < previousEnd || item.end <= item.start || item.end > sample.text.length ||
        sample.text.slice(item.start, item.end) !== item.original || ids.has(item.occurrenceId)) {
      throw new Error(`Invalid UTF-16 span or occurrence ID in ${sample.id}`);
    }
    previousEnd = item.end;
    ids.add(item.occurrenceId);
  }
  for (const key of ["schemaVersion", "editorId", "paragraphId", "revision", "preferencesVersion"]) {
    if (request[key] !== analysis[key]) throw new Error(`Mismatched snapshot in ${sample.id}`);
  }
  const actual = analysis.suggestions.map(item => [item.category, item.original, item.replacements[0]]);
  for (const [category, original, replacement] of actual) {
    if (category === "clarity" && JSON.stringify(original.match(/\p{Nd}+/gu)) !== JSON.stringify(replacement.match(/\p{Nd}+/gu))) {
      throw new Error(`Clarity suggestion changed a number in ${sample.id}`);
    }
  }
  // The correspondence cases specify unique edit targets and expect the
  // resulting sentence to need no further suggestions.
  if (correspondence && sample.edits.length) {
    const expected = applyEdits(sample.text, sample.edits.map(([, original, replacement]) => ({
      ...span(sample.text, { original }), original, replacement,
    })));
    const edited = applyEdits(sample.text, analysis.suggestions);
    if (edited === expected) {
      const next = checker({ ...request, text: edited, revision: request.revision + 1 });
      if (next.suggestions.length) throw new Error(`Unexpected follow-up edit in ${sample.id}`);
    } else if (JSON.stringify(actual) === JSON.stringify(sample.edits)) {
      throw new Error(`Wrong occurrence edited in ${sample.id}`);
    }
  }
  const passed = analysis.language === sample.language && JSON.stringify(actual) === JSON.stringify(sample.edits);
  const language = summary[sample.language] ??= {};
  const tally = language[sample.check] ??= { passed: 0, total: 0, categories: {} };
  tally.total++;
  tally.passed += Number(passed);
  const check = byCheck[sample.check] ??= { passed: 0, total: 0 };
  check.total++;
  check.passed += Number(passed);
  for (const category of sample.check === "correctness" ? correctness : sample.check === "clarity" ? ["clarity"] : []) {
    const counts = tally.categories[category] ??= { truePositive: 0, falsePositive: 0, falseNegative: 0, cleanCases: 0 };
    const expected = sample.edits.filter(edit => edit[0] === category).map(edit => JSON.stringify(edit));
    const observed = actual.filter(edit => edit[0] === category).map(edit => JSON.stringify(edit));
    if (!expected.length && !observed.length) counts.cleanCases++;
    for (const edit of observed) {
      const match = expected.indexOf(edit);
      if (match < 0) counts.falsePositive++;
      else {
        expected.splice(match, 1);
        counts.truePositive++;
      }
    }
    counts.falseNegative += expected.length;
  }
  return { ...sample, detectedLanguage: analysis.language, actual, spans: analysis.suggestions.map(item => ({
    start: item.start, end: item.end, occurrenceId: item.occurrenceId,
  })), passed };
});

console.log(JSON.stringify({
  evaluator: "Codex AI-assisted synthetic review of correctness, finished-sentence clarity and routing with exact UTF-16 checks",
  fixtureSha256: Object.fromEntries(fixtureFiles.map((file, index) =>
    [file, createHash("sha256").update(corpora[index]).digest("hex")])),
  wasmSha256: createHash("sha256").update(wasm).digest("hex"),
  cases: results.length, passed: results.filter(row => row.passed).length, byCheck, summary, results,
}, null, 2));
if (results.some(row => !row.passed)) process.exitCode = 1;
