import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { mkdir, readFile, writeFile } from "node:fs/promises";
import { dirname, resolve } from "node:path";
import { openChecker } from "../../apps/word/checker.mjs";

const corpusPath = new URL("../../fixtures/english-heldout.jsonl", import.meta.url);
const enginePath = new URL("../target/wasm32-unknown-unknown/release/writing_engine.wasm", import.meta.url);
const destination = resolve(process.argv[2] ?? "evidence/TASK-19-evaluation.json");
const [data, wasm] = await Promise.all([readFile(corpusPath), readFile(enginePath)]);
const check = await openChecker(wasm);
const cases = data.toString("utf8").trim().split(/\r?\n/).map(line => JSON.parse(line));
const categories = ["spelling", "grammar", "punctuation"];
const controlGroups = ["clean", "proper_names", "structured"];
const empty = () => ({ gold: 0, predicted: 0, matched: 0, topOne: 0, topAny: 0, falsePositives: 0, missed: 0 });
const metric = Object.fromEntries(categories.map(category => [category, empty()]));
const groupStats = Object.fromEntries(controlGroups.map(group => [group, {
  passages: 0, flaggedPassages: 0, falsePositives: Object.fromEntries(categories.map(category => [category, 0])),
}]));

const tokenCharacter = /[\p{L}\p{M}\p{N}_]/u;
function span(text, { original, tokenOccurrence = 1 }) {
  let position = 0;
  let occurrence = 0;
  while (position < text.length) {
    const start = text.indexOf(original, position);
    if (start < 0) break;
    const end = start + original.length;
    position = end;
    if (tokenCharacter.test(original[0]) && tokenCharacter.test(text[start - 1] ?? "") ||
        tokenCharacter.test(original.at(-1)) && tokenCharacter.test(text[end] ?? "")) continue;
    if (++occurrence === tokenOccurrence) return { start, end };
  }
  throw new Error("Corpus label is missing from a passage: " + original);
}

const ids = new Set();
const outcomes = [];
for (const [revision, sample] of cases.entries()) {
  assert.ok(!ids.has(sample.id), "duplicate passage ID");
  ids.add(sample.id);
  const expected = sample.expected.map(error => ({ ...error, ...span(sample.text, error) }));
  const result = check({
    schemaVersion: 1, editorId: "english-evaluation", paragraphId: sample.id,
    revision, locale: "en-US", text: sample.text, preferencesVersion: 1,
  });
  assert.equal(result.revision, revision);
  let previousEnd = 0;
  const matches = new Set();
  const predictions = [];
  for (const item of result.suggestions) {
    assert.ok(categories.includes(item.category) || ["clarity", "vocabulary", "fluency"].includes(item.category), item.category);
    assert.ok(item.start >= previousEnd && item.end > item.start);
    assert.equal(sample.text.slice(item.start, item.end), item.original);
    assert.ok(item.replacements.length && new Set(item.replacements).size === item.replacements.length);
    previousEnd = item.end;

    if (!categories.includes(item.category)) continue;
    const count = metric[item.category];
    count.predicted++;
    const index = expected.findIndex((target, own) =>
      !matches.has(own) && target.category === item.category && target.start === item.start && target.end === item.end);
    const rank = index < 0 ? null : item.replacements.indexOf(expected[index].replacement) + 1;
    if (index >= 0) {
      matches.add(index);
      count.matched++;
      if (rank === 1) count.topOne++;
      if (rank > 0) count.topAny++;
    } else {
      count.falsePositives++;
    }
    predictions.push({ category: item.category, rule: item.ruleId, start: item.start, end: item.end,
      original: item.original, replacements: item.replacements, rank });
  }

  for (const [index, item] of expected.entries()) {
    metric[item.category].gold++;
    if (!matches.has(index)) metric[item.category].missed++;
  }

  if (sample.group in groupStats) {
    const group = groupStats[sample.group];
    assert.equal(expected.length, 0);
    group.passages++;
    if (predictions.length) group.flaggedPassages++;
    for (const item of predictions) group.falsePositives[item.category]++;
  }
  outcomes.push({ id: sample.id, group: sample.group, expected, predictions });
}

const fraction = (numerator, denominator) => denominator ? numerator / denominator : null;
for (const row of Object.values(metric)) {
  row.precision = fraction(row.matched, row.predicted);
  row.recall = fraction(row.matched, row.gold);
  row.topOnePrecision = fraction(row.topOne, row.predicted);
  row.topOneRecall = fraction(row.topOne, row.gold);
  row.topOneAccuracyOnMatched = fraction(row.topOne, row.matched);
  row.topAnyRecall = fraction(row.topAny, row.gold);
}

const report = {
  corpus: { path: "fixtures/english-heldout.jsonl", sha256: createHash("sha256").update(data).digest("hex"), passages: cases.length },
  engine: { sha256: createHash("sha256").update(wasm).digest("hex"), abi: 1 },
  scoring: {
    detection: "A prediction matches one gold label by exact category and UTF-16 span.",
    ranking: "Rank 1 is the first replacement. Rank 0 indicates the intended correction was absent; null is a detection false positive.",
    controls: "A flagged passage has one or more predictions in a group with no gold errors.",
  },
  results: metric,
  controls: groupStats,
  outcomes,
};
await mkdir(dirname(destination), { recursive: true });
await writeFile(destination, JSON.stringify(report, null, 2) + "\n");
console.log(JSON.stringify({ corpus: report.corpus, results: metric, controls: groupStats }, null, 2));
