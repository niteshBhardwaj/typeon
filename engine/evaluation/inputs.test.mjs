import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import { applyEdits, span } from "./labels.mjs";

// These are input integrity checks. Only a built checker can measure accuracy.
const read = path => readFileSync(new URL(path, import.meta.url));
const lines = path => new TextDecoder("utf-8", { fatal: true }).decode(read(path)).trimEnd().split(/\r?\n/);

test("the English lookup table is strictly sorted and has a region byte for each word", () => {
  const dictionary = lines("../crates/checker/lexicon/english.tsv");
  const regions = read("../crates/checker/lexicon/regions.bin");
  assert.ok(dictionary.length > 0);
  assert.equal(regions.length, dictionary.length);
  let prior = "";
  for (let i = 0; i < dictionary.length; i++) {
    const [word, tier, ...extra] = dictionary[i].split("\t");
    assert.ok(!extra.length && /^[a-z]+(?:'[a-z]+)*$/.test(word) && word > prior, word);
    assert.ok(/^\d+$/.test(tier) && Number(tier) <= 75, word);
    assert.ok(regions[i] > 0 && regions[i] <= 31, word);
    prior = word;
  }
});

test("correspondence labels are unique, unambiguous and produce stable targets", () => {
  const seenIds = new Set();
  const seenTexts = new Set();
  for (const name of ["correspondence-review", "correspondence-followup"]) {
    const rows = lines("../../fixtures/" + name + ".jsonl").map(JSON.parse);
    assert.ok(rows.length);
    for (const { id, text, language, check, edits } of rows) {
      assert.ok(id && !seenIds.has(id), id);
      assert.ok(text && !seenTexts.has(text), id);
      seenIds.add(id);
      seenTexts.add(text);
      assert.match(language, /^[a-z]{2}$/);
      assert.ok(["correctness", "clarity"].includes(check), id);
      const target = applyEdits(text, edits.map(([category, original, replacement]) => {
        assert.ok(check === "clarity" ? category === "clarity" :
          ["spelling", "grammar", "punctuation"].includes(category), id);
        assert.equal(text.indexOf(original), text.lastIndexOf(original), id);
        assert.notEqual(original, replacement, id);
        return { ...span(text, { original }), original, replacement };
      }));
      assert.ok(target.isWellFormed(), id);
      assert.equal(text !== target, edits.length > 0, id);
    }
  }
});

test("everyday examples have unique input, complete output and no contradictory second pass", () => {
  const [header, ...rows] = lines("../../fixtures/everyday-english.tsv");
  assert.equal(header, "input\texpected");
  const examples = new Map();
  for (const row of rows) {
    const [input, expected, ...extra] = row.split("\t");
    assert.ok(input && expected && !extra.length, row);
    assert.ok(!examples.has(input), input);
    examples.set(input, expected);
  }
  assert.ok(examples.size);
  for (const target of examples.values()) {
    if (examples.has(target)) assert.equal(examples.get(target), target);
  }
});

for (const name of ["english-heldout", "english-transfer"]) {
  test(name + " labels resolve to non-overlapping UTF-16 ranges and produce well-formed sentences", () => {
    const ids = new Set();
    for (const row of lines("../../fixtures/" + name + ".jsonl").map(JSON.parse)) {
      assert.ok(row.id && !ids.has(row.id), row.id);
      ids.add(row.id);
      const edits = row.expected.map(label => {
        assert.ok(["spelling", "grammar", "punctuation"].includes(label.category));
        assert.notEqual(label.original, label.replacement);
        return { ...label, ...span(row.text, label) };
      });
      const target = applyEdits(row.text, edits);
      assert.ok(target.isWellFormed(), row.id);
      assert.equal(target !== row.text, row.group === "error", row.id);
    }
    assert.ok(ids.size);
  });
}

test("label lookup counts complete tokens after emoji and refuses empty or overlapping labels", () => {
  const text = "😀 catalog cat cat";
  const edit = { original: "cat", replacement: "dog", tokenOccurrence: 2 };
  const found = { ...edit, ...span(text, edit) };
  assert.equal(found.start, text.lastIndexOf("cat"));
  assert.equal(applyEdits(text, [found]), "😀 catalog cat dog");
  assert.throws(() => span(text, { original: "" }), /Invalid corpus label/);
  assert.throws(() => applyEdits(text, [found, found]), assert.AssertionError);
});
