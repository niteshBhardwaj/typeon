// The native ABI test consumes this JSON directly over a pipe. Only use local fixtures.
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { openChecker } from "../../apps/word/checker.mjs";

const check = await openChecker(readFileSync(new URL(
  "../target/wasm32-unknown-unknown/release/writing_engine.wasm", import.meta.url)));
const fixture = name => readFileSync(new URL("../../fixtures/" + name, import.meta.url), "utf8").trimEnd();
const rows = name => fixture(name + ".jsonl").split(/\r?\n/).map(JSON.parse);
const cases = [];
const ids = new Set();

function compare(id, text, options = {}) {
  assert.ok(!ids.has(id), "Duplicate case " + id);
  ids.add(id);
  assert.equal(typeof text, "string", id);
  const request = {
    schemaVersion: 1, editorId: "parity", paragraphId: id, revision: cases.length + 1,
    preferencesVersion: 7, locale: "en-US", text, ...options,
  };
  const response = check(request);
  for (const key of ["schemaVersion", "editorId", "paragraphId", "revision", "preferencesVersion"])
    assert.equal(response[key], request[key], id + " " + key);
  let end = 0;
  const occurrences = new Set();
  for (const item of response.suggestions) {
    assert.ok(item.occurrenceId && !occurrences.has(item.occurrenceId), id);
    occurrences.add(item.occurrenceId);
    assert.ok(item.ruleId && item.explanation && item.replacements.length, id);
    assert.equal(new Set(item.replacements).size, item.replacements.length, id);
    assert.ok(!item.replacements.includes(item.original), id);
    assert.ok(item.start >= end && item.start < item.end && item.end <= text.length, id);
    assert.equal(text.slice(item.start, item.end), item.original, id);
    end = item.end;
  }
  cases.push({ request, response });
  return response;
}

const everyday = fixture("everyday-english.tsv").split(/\r?\n/).slice(1);
assert.ok(everyday.length);
for (const languageMode of [undefined, "auto"]) {
  const mode = languageMode ?? "locale";
  for (const [index, row] of everyday.entries())
    compare("everyday/" + mode + "/" + index, row.split("\t")[0], { languageMode });
  for (const name of ["english-heldout", "english-transfer"])
    for (const row of rows(name))
      compare(name + "/" + mode + "/" + row.id, row.text, { languageMode });
}
for (const name of ["multilingual-review", "multilingual-packs-review", "correspondence-review", "correspondence-followup"])
  for (const row of rows(name))
    compare(name + "/" + row.id, row.text, {
      locale: row.locale ?? "en-US", languageMode: row.mode ?? "auto", preferences: row.preferences,
    });
for (const row of rows("style-review"))
  compare("style/" + row.id, row.text);
for (const row of rows("delivery-review"))
  compare("delivery/" + row.id, row.text, {
    locale: row.locale ?? "en-US",
    preferences: { tone: row.toneEnabled ?? true, impact: row.impactEnabled ?? false },
  });
const { alpha, beta } = JSON.parse(fixture("style-guides/task-39.json"));
const guideText = [
  "~~~", "I sent the onboarding package.", "~~~",
  "> I sent the onboarding package.", "We sent the onboarding package.",
].join("\r\n");
for (const languageMode of [undefined, "auto"]) {
  const result = compare("guide/" + (languageMode ?? "locale"), guideText, {
    languageMode, organizationGuide: { organization: "northwind", group: "editing", version: 1, pack: alpha },
  });
  assert.deepEqual(result.suggestions.map(s => [s.start, s.source, s.replacements[0]]),
    [[guideText.lastIndexOf("onboarding package"), "organization", "welcome kit"]]);
}
for (const row of rows("style-guides/brand-tone-review"))
  for (const [organization, pack] of [["northwind", alpha], ["harbour", beta]])
    compare(organization + "/" + row.id, row.text, {
      languageMode: "auto", preferences: { tone: row.toneEnabled !== false },
      organizationGuide: { organization, group: "editing", version: 1, pack },
    });

compare("empty", "");
compare("utf16", "👩🏽‍💻 Cafe\u0301. I recieved teh file.\r\nI recieved teh file.", { revision: 2 ** 32 + 1 });
compare("personal", "I recieved teh file.", { preferences: { personalWords: ["recieved"] } });
compare("selection", "Send the report by Friday!!", { selectionToneOnly: true, preferences: { tone: true } });
compare("consistency", "We met on 2026-04-16.\nWe will meet on April 18, 2026.", { consistencyOnly: true });

process.stdout.write(JSON.stringify(cases));
