import assert from "node:assert/strict";
import test from "node:test";
import { estimateText, validParagraphs } from "./estimate.mjs";

const words = (prefix, count) => Array(count).fill(prefix).join(" ");
const table = new Map([["high", 0.90], ["medium", 0.60], ["low", 0.20], ["dense", null]]);
const model = { isEnglish: text => !text.startsWith("foreign"), score: async text => table.get(text.split(" ")[0]) };

test("reports stronger, weaker and uncertain signals without converting scores to authorship percentages", async () => {
  for (const [input, expected] of [["high", "stronger"], ["medium", "uncertain"], ["low", "weaker"]]) {
    const result = await estimateText([words(input, 100)], model);
    assert.equal(result.label, expected);
    assert.equal(result.windows[expected], 1);
    assert.equal(result.assessedWords, 100);
  }
  const mixed = await estimateText([words("high", 125), words("low", 110), words("medium", 140)], model);
  assert.equal(mixed.label, "mixed");
  assert.deepEqual(mixed.windows, { stronger: 1, weaker: 1, uncertain: 1 });
  assert.equal(mixed.assessedWords, 375);
});

test("accounts for every captured word and abstains on short, unsupported and token-dense passages", async () => {
  const result = await estimateText([words("high", 99), words("foreign", 112), words("dense", 119)], model);
  assert.deepEqual(result, { label: "abstained", assessedWords: 0, assessedParagraphs: 0, totalWords: 330,
    windows: { stronger: 0, weaker: 0, uncertain: 0 }, omittedWords: { short: 99, language: 112, tokenLimit: 119 } });
  const partial = await estimateText([words("low", 100), words("foreign", 105)], model);
  assert.equal(partial.assessedWords, 100);
  assert.equal(partial.totalWords, 205);
  assert.equal(partial.assessedParagraphs, 1);
});

test("splits long paragraphs into complete non-overlapping passages without dropping their last words", async () => {
  const input = words("high", 401);
  const observed = [];
  const result = await estimateText([input], { ...model, score: async text => { observed.push(text); return 0.99; } });
  assert.equal(observed.join(""), input);
  assert.equal(result.assessedWords, 401);
  assert.equal(result.assessedParagraphs, 1);
  assert.equal(result.windows.stronger, 3);
});

test("a cancelled result is discarded and unsafe input bounds are rejected", async () => {
  let cancelled = false;
  const stale = await estimateText([words("high", 100)], { ...model, score: async () => { cancelled = true; return 1; } },
    () => cancelled);
  assert.equal(stale, null);
  assert.equal(validParagraphs(Array(8).fill("x".repeat(4096))), true);
  assert.equal(validParagraphs(Array(9).fill("x".repeat(4096))), false);
  assert.equal(validParagraphs(Array(41).fill("")), false);
  assert.equal(validParagraphs(["x".repeat(4097)]), false);
  assert.equal(validParagraphs([{}]), false);
});
