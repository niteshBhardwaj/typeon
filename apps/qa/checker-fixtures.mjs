// Produce synthetic replies from existing labels for the managed contract
// check. These inputs cannot be used to measure checker accuracy.
import "./offline-guard.mjs";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { applyEdits, span } from "../../engine/evaluation/labels.mjs";

function rows(name) {
  const bytes = readFileSync(new URL("../../fixtures/" + name + ".jsonl", import.meta.url));
  return new TextDecoder("utf-8", { fatal: true }).decode(bytes).trimEnd().split(/\r?\n/).map(JSON.parse);
}

const cases = [];
function include(id, text, edits) {
  const snapshot = { schemaVersion: 1, editorId: "fixture", paragraphId: id, revision: 2 ** 32 + cases.length,
    preferencesVersion: 2 };
  const suggestions = edits.sort((a, b) => a.start - b.start).map(({ start, end, category, original, replacement }, i) => ({
    occurrenceId: "fixture:" + i, ruleId: "fixture", category, source: "local", start, end, original,
    replacements: [replacement], explanation: "Fixture",
  }));
  cases.push({
    request: { ...snapshot, locale: "en-US", text },
    reply: { ...snapshot, suggestions },
    expected: applyEdits(text, suggestions),
  });
}

for (const name of ["english-heldout", "english-transfer"]) {
  for (const row of rows(name))
    include(name + "/" + row.id, row.text, row.expected.map(label => ({ ...label, ...span(row.text, label) })));
}
for (const name of ["multilingual-review", "multilingual-packs-review"]) {
  for (const row of rows(name)) {
    // The multilingual labels specify edits in document order, without offsets.
    let end = 0;
    const edits = row.edits.map(([category, original, replacement]) => {
      const start = row.text.indexOf(original, end);
      assert.ok(start >= end && original.length && original !== replacement, row.id);
      end = start + original.length;
      return { start, end, category, original, replacement };
    });
    include(name + "/" + row.id, row.text, edits);
  }
}
assert.equal(new Set(cases.map(item => item.request.paragraphId)).size, cases.length);
assert.ok(cases.length);
// Keep the pipe independent of the active Windows console code page.
process.stdout.write(Buffer.from(JSON.stringify(cases)).toString("base64"));
