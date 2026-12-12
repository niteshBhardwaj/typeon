import { createHash } from "node:crypto";
import { readFile } from "node:fs/promises";
import { openChecker } from "../../apps/word/checker.mjs";

const checker = await openChecker(await readFile(new URL("../target/wasm32-unknown-unknown/release/writing_engine.wasm", import.meta.url)));
const corpus = await readFile(new URL("../../fixtures/style-review.jsonl", import.meta.url));
const cases = corpus.toString("utf8").trim().split(/\r?\n/).map(line => JSON.parse(line));
const categories = new Set(["clarity", "vocabulary", "fluency"]);
const counts = new Map();
const review = [];
for (const { id, corpus: category, text, expected, check } of cases) {
  const analysis = checker({
    schemaVersion: 1, editorId: "style-evaluation", paragraphId: id, revision: 1,
    locale: "en-US", text, preferencesVersion: 1,
  });
  const suggestions = analysis.suggestions.map(item => {
    if (text.slice(item.start, item.end) !== item.original) throw new Error(`Invalid UTF-16 span in ${id}`);
    return {
      category: item.category,
      rule: item.ruleId,
      before: item.original,
      alternatives: item.replacements.map(replacement => text.slice(0, item.start) + replacement + text.slice(item.end)),
    };
  });
  const actual = suggestions.filter(item => categories.has(item.category));
  const wordingRule = expected === null ? null :
    suggestions.find(item => item.alternatives[0] === expected)?.rule ?? null;
  const expectedRule = ({ clarity: /^clarity\./, vocabulary: /^vocabulary\./,
    fluency: /^fluency\.(?!inclusive$)/, inclusive: /^fluency\.inclusive$/ })[category];
  const match = expected === null ? -1 : actual.findIndex(item => expectedRule.test(item.rule) && item.alternatives[0] === expected);
  const row = counts.get(category) ?? { cases: 0, expected: 0, emitted: 0, matched: 0, wordingMatched: 0, falsePositives: 0, missed: 0 };
  row.cases++;
  row.expected += expected !== null ? 1 : 0;
  row.emitted += actual.length;
  row.matched += match >= 0 ? 1 : 0;
  row.wordingMatched += wordingRule !== null ? 1 : 0;
  row.falsePositives += actual.length - (match >= 0 ? 1 : 0);
  row.missed += expected !== null && match < 0 ? 1 : 0;
  counts.set(category, row);
  review.push({ id, category, text, expected, check, actual, wordingRule,
    outcome: match >= 0 ? "matched" : expected !== null ? "missed" : actual.length ? "flagged control" : "clean control" });
}
console.log(JSON.stringify({
  corpusSha256: createHash("sha256").update(corpus).digest("hex"),
  totals: Object.fromEntries(counts),
  review,
}, null, 2));
