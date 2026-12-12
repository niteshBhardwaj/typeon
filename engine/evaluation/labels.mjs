import assert from "node:assert/strict";

const tokenCharacter = /[\p{L}\p{M}\p{N}_]/u;
export function span(text, { original, tokenOccurrence = 1 }) {
  assert.ok(typeof original === "string" && original.length && Number.isSafeInteger(tokenOccurrence) && tokenOccurrence > 0,
    "Invalid corpus label");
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

// Compare the text a writer would get after accepting every correctness edit.
// Keep exact span and category scoring independent of this comparison.
export function applyEdits(text, edits) {
  let end = 0;
  let result = "";
  for (const edit of [...edits].sort((a, b) => a.start - b.start)) {
    assert.ok(edit.start >= end && edit.end > edit.start && edit.end <= text.length);
    assert.equal(text.slice(edit.start, edit.end), edit.original);
    const replacement = edit.replacement ?? edit.replacements[0];
    assert.equal(typeof replacement, "string");
    result += text.slice(end, edit.start) + replacement;
    end = edit.end;
  }
  return result + text.slice(end);
}
