import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import test from "node:test";
import { openChecker } from "./checker.mjs";
import { ReviewSession, createReviewChecker } from "./review.mjs";
import { WordAdapter } from "./word-adapter.mjs";
import { Authorship } from "./authorship.mjs";
import { FakeWord } from "./fake-word.mjs";

const checker = await openChecker(await readFile(new URL("./dist/writing_engine.wasm", import.meta.url)));
const fixture = JSON.parse(await readFile(new URL("../../fixtures/agreement.json", import.meta.url)));

const sample = "We was ready. Use teh box in order to go.";
const fixed = "We were ready. Use the box to go.";

function localSession(host, analyze = checker) {
  return new ReviewSession(new WordAdapter(host, true), analyze, "word-local");
}

test("Go to text confirms the exact occurrence and rejects a changed paragraph or retired review", async () => {
  for (const mode of ["ignored", "wrong occurrence", "changed", "retired", "correct"]) {
    const host = new FakeWord(["We was ready. We was ready."]);
    const session = localSession(host);
    const scope = await session.refresh("document");
    const item = scope.items.filter(entry => entry.original === "was")[1];
    let current = true;
    host.onSync = () => {
      if (!host.pending.length) return;
      if (mode === "ignored") host.pending.length = 0;
      if (mode === "wrong occurrence") host.pending.push(() => { host.selection = { index: 0, start: 3, end: 6 }; });
      if (mode === "changed") host.lines[0] += " More.";
      if (mode === "retired") current = false;
    };
    assert.equal(await session.act(item, "select", () => current), mode === "correct" ? "selected" : "stale", mode);
    assert.deepEqual(host.history, []);
    await session.clear();
  }
});

test("desktop viewing mode keeps navigation and previews available and rechecks access before writing", async () => {
  const host = new FakeWord([sample]);
  let writable = false;
  const adapter = new WordAdapter(host, true, false, null, null, null, () => writable);
  const session = new ReviewSession(adapter, checker, "word-local");
  const scope = await session.refresh("cursor");
  assert.equal(host.annotations.size, 0);
  assert.equal(await session.act(scope.items[0], "select", () => true), "selected");
  assert.equal(await session.act(scope.items[0], "replace", () => true), "readonly");
  const preview = await session.refresh("improve");
  assert.equal(session.preview.text, "were"); // Go to text selected just "was".
  assert.equal(await session.acceptPreview(preview.passage, () => true), "readonly");
  writable = true;
  host.onSync = () => { writable = false; };
  assert.equal(await session.acceptPreview(preview.passage, () => true), "readonly");
  assert.deepEqual(host.history, []);
  assert.deepEqual(host.lines, [sample]);
  host.onSync = null;
  writable = true;
  assert.equal(await session.acceptPreview(preview.passage, () => true), "applied");
  await session.clear();
});

test("Improve previews the middle paragraph locally and writes only the three verified corrections", async () => {
  const host = new FakeWord(["Heading.", sample, "After."], 1, true);
  const session = localSession(host);
  const scope = await session.refresh("improve");
  assert.equal(scope.passage.selected, false);
  assert.equal(session.preview.text, fixed);
  assert.equal(session.preview.changes.length, 3);
  assert.deepEqual([...new Set(host.reads)], [1]);
  assert.equal(host.annotations.size, 0);
  assert.deepEqual(host.history, []);
  assert.equal(await session.acceptPreview(scope.passage, () => true), "applied");
  assert.equal(await session.acceptPreview(scope.passage, () => true), "stale");
  assert.deepEqual(host.lines, ["Heading.", fixed, "After."]);
  assert.equal(host.history.length, 3);
  assert.ok(host.history.every(edit => edit.tracking && edit.index === 1));
  await session.clear();
  assert.equal(host.tracked.size, 0);
  assert.equal(host.trackedSelections.size, 0);
});

test("Improve selects the exact repeated sentence after emoji, honors dismiss and restore, and keeps its neighbors", async () => {
  const sentence = "Use teh box in order to go.";
  const prefix = "😀 " + sentence + " ";
  const host = new FakeWord([prefix + sentence + " We was ready."]);
  host.selection = { index: 0, start: prefix.length, end: prefix.length + sentence.length };
  const session = localSession(host);
  const scope = await session.refresh("improve");
  assert.equal(scope.passage.selected, true);
  assert.deepEqual(scope.items.map(item => item.original), ["teh", "in order to"]);
  assert.equal(session.preview.text, "Use the box to go.");
  assert.equal(await session.act(scope.items[0], "dismiss", () => true), "dismissed");
  assert.equal(session.preview.text, "Use teh box to go.");
  assert.equal(await session.restore(session.lastDismissal, () => true), "restored");
  assert.equal(session.preview.text, "Use the box to go.");
  assert.equal(await session.acceptPreview(scope.passage, () => true), "applied");
  assert.deepEqual(host.lines, [prefix + "Use the box to go. We was ready."]);
});

test("Improve rejects a moved selection, identical paragraph, stale document, lost focus and fields", async () => {
  for (const reason of ["selection", "paragraph", "text", "focus", "field"]) {
    const host = new FakeWord([sample, sample]);
    host.selection = { index: 0, start: 3, end: 6 };
    const session = localSession(host);
    const scope = await session.refresh("improve");
    assert.equal(session.preview.text, "were");
    if (reason === "selection") host.selection = { index: 0, start: 0, end: 6 };
    if (reason === "paragraph") host.selection.index = 1;
    if (reason === "text") host.lines[0] += " Changed.";
    if (reason === "field") host.fieldParagraph = 0;
    assert.equal(await session.acceptPreview(scope.passage, () => reason !== "focus"),
      reason === "field" ? "structured" : "stale", reason);
    assert.equal(host.history.length, 0);
  }
});

test("Improve excludes partial words, keeps a paragraph terminator and refuses multi-paragraph ranges before reading", async () => {
  const host = new FakeWord([sample, "Another paragraph."]);
  const session = localSession(host);
  host.selection = { index: 0, start: 0, end: sample.length + 2 };
  assert.equal(await session.refresh("improve"), null);
  assert.deepEqual(host.reads, []);
  host.selection = { index: 0, start: 4, end: sample.indexOf("teh") + 2 };
  const partial = await session.refresh("improve");
  assert.deepEqual(partial.items, []);
  assert.equal(session.preview, null);
  assert.equal(await session.acceptPreview(partial.passage, () => true), "unavailable");
  host.selection = { index: 0, start: 0, end: sample.length + 1 };
  const full = await session.refresh("improve");
  assert.equal(full.passage.original, sample);
  assert.equal(session.preview.text, fixed);
  assert.equal(await session.acceptPreview(full.passage, () => true), "applied");
  assert.deepEqual(host.lines, [fixed, "Another paragraph."]);
  await session.clear();
  assert.equal(host.trackedSelections.size, 0);
});

test("a local Word preview stays editable while read-only, but never dispatches a write without permission", async () => {
  const host = new FakeWord([sample]);
  let writable = false;
  const web = { isCurrent: () => true, canWrite: () => writable };
  const session = new ReviewSession(new WordAdapter(host, false, false, null, null, web), request => {
    assert.equal(request.organizationGuide, undefined);
    const result = checker(request);
    result.suggestions.find(item => item.original === "teh").replacements.push("a");
    return result;
  }, "web-improve");
  const scope = await session.refresh("improve", { version: 1 });
  const typo = scope.items.find(item => item.original === "teh");
  assert.equal(session.choose(typo, typo.replacements.indexOf("a")), true);
  assert.equal(session.preview.text, "We were ready. Use a box to go.");
  assert.equal(await session.acceptPreview(scope.passage, () => true), "readonly");
  assert.deepEqual(host.history, []);
  writable = true;
  const first = session.acceptPreview(scope.passage, () => true);
  assert.equal(await session.acceptPreview(scope.passage, () => true), "stale");
  assert.equal(await first, "applied");
  assert.deepEqual(host.lines, ["We were ready. Use a box to go."]);
});

test("Improve cancels a late preview and rejects overlapping corrections and unsafe selection boundaries", async () => {
  for (const text of [" ", "a".repeat(4097)]) {
    const host = new FakeWord([text]);
    assert.equal(await localSession(host).refresh("improve"), null);
    assert.equal(host.tracked.size, 0);
  }
  const host = new FakeWord(["😀 " + sample]);
  host.selection = { index: 0, start: 1, end: 8 };
  assert.equal(await localSession(host).refresh("improve"), null);
  host.selection = null;
  const session = localSession(host, request => {
    session.invalidate();
    return checker(request);
  });
  assert.equal(await session.refresh("improve"), null);
  assert.equal(host.trackedSelections.size, 0);
  const overlap = localSession(host, request => {
    const result = checker(request);
    result.suggestions.push({ ...result.suggestions[0], occurrenceId: "conflict" });
    return result;
  });
  const scope = await overlap.refresh("improve");
  assert.equal(overlap.preview, null);
  assert.equal(await overlap.acceptPreview(scope.passage, () => true), "unavailable");
  assert.deepEqual(host.history, []);
});

test("a stalled Word checker releases tracked paragraphs and retries only on a new review", async () => {
  const workers = [];
  const analyze = createReviewChecker(null, () => {
    const worker = {
      terminate() { this.stopped = true; },
      postMessage(message) { this.message = message; },
    };
    workers.push(worker);
    return worker;
  }, 50);
  const host = new FakeWord(["We was ready."]);
  const session = new ReviewSession(new WordAdapter(host, false), analyze, "timeout");
  await assert.rejects(session.refresh(), /timed out/);
  assert.equal(host.tracked.size, 0);
  assert.equal(workers.length, 1);
  assert.equal(workers[0].stopped, true);
  const retry = session.refresh();
  await new Promise(resolve => setImmediate(resolve));
  const { id, request } = workers[1].message;
  workers[0].onmessage({ data: { id, result: {} } });
  workers[0].onerror();
  workers[1].onmessage({ data: { id, result: checker(request) } });
  assert.equal((await retry).items[0].original, "was");
  await session.clear();
});

test("Word uses the real Rust checker and returns both UTF-16 offsets after the emoji", () => {
  const result = checker({ ...fixture.request, text: "😀 We was ready. We was ready." });
  assert.equal(result.revision, fixture.request.revision);
  assert.deepEqual(result.suggestions.map(({ start, end, original }) => [start, end, original]),
    [[6, 9, "was"], [20, 23, "was"]]);
});

test("an old Word edit result cannot invalidate a later review", async () => {
  const host = new FakeWord(["We was ready."]);
  const adapter = new WordAdapter(host, false);
  const session = new ReviewSession(adapter, checker, "delayed-edit");
  let finish;
  adapter.edit = () => new Promise(resolve => { finish = resolve; });
  const first = await session.refresh();
  const pending = session.act(first.items[0], "replace", () => true);
  const fresh = await session.refresh();
  finish("stale");
  assert.equal(await pending, "stale");
  assert.equal(session.scope, fresh);
  assert.equal(session.choose(fresh.items[0], 0), true);
  await session.clear();
  assert.equal(host.tracked.size, 0);
});

test("late Word consistency results cannot release a newer edit with the same key", async () => {
  const host = new FakeWord(["Send an email.", "Log an email.", "Read an e-mail, then save the e-mail."]);
  const adapter = new WordAdapter(host, false);
  const session = new ReviewSession(adapter, checker, "delayed-consistency");
  const replies = [];
  adapter.editGroup = () => new Promise(resolve => { replies.push(resolve); });
  const replace = scope => session.actOnConsistency(scope.consistency[0], "replace", () => true);
  const pending = replace(await session.refresh("document"));
  const fresh = await session.refresh("document");
  const current = replace(fresh);
  replies[0]("readonly");
  assert.equal(await pending, "readonly");
  const duplicate = replace(fresh);
  assert.equal(replies.length, 2);
  assert.equal(await duplicate, "stale");
  replies[1]("applied");
  assert.equal(await current, "applied");
  assert.equal(session.scope, null);
  await session.clear();
});

test("Word ignores malformed entries and split emoji while keeping the verified correction", async () => {
  const host = new FakeWord(["😀 We was ready."]);
  const session = new ReviewSession(new WordAdapter(host, true), request => {
    const result = checker(request);
    const item = result.suggestions[0];
    result.suggestions.unshift(null,
      { ...item, start: 0, end: 1, original: request.text[0] },
      { ...item, start: 1, end: 2, original: request.text[1] },
      { ...item, category: null }, { ...item, occurrenceId: "" });
    return result;
  }, "malformed");
  const scope = await session.refresh();
  assert.deepEqual(scope.items.map(item => [item.original, item.start, item.end]), [["was", 6, 9]]);
  assert.equal(host.annotations.size, 1);
  assert.equal(await session.act(scope.items[0], "replace", () => true), "applied");
  assert.equal(host.lines[0], "😀 We were ready.");
  await session.clear();
});

test("the Word adapter only captures five nearby paragraphs and omits overlong analysis", async () => {
  const lines = Array.from({ length: 70 }, (_, i) => `Paragraph ${i}.`);
  lines[28] = "x".repeat(4097);
  lines[3] = "Far scope. We was ready.";
  lines[30] = "Local scope. We was ready.";
  const host = new FakeWord(lines, 30);
  const session = new ReviewSession(new WordAdapter(host, false), checker, "document-a");

  const scope = await session.refresh();
  assert.deepEqual(scope.paragraphs.map(item => item.text), [lines[29], lines[30], lines[31], lines[32]]);
  assert.deepEqual(host.reads, [28, 29, 30, 31, 32]);
  assert.equal(scope.skipped, 1);
  assert.equal(scope.items.length, 1);
  assert.equal(scope.annotationState, "unavailable");
  await session.clear();
  assert.equal(host.tracked.size, 0);
});

test("Word Online pages through the document body and applies only the reviewed occurrence", async () => {
  const lines = Array.from({ length: 83 }, (_, index) => `Paragraph ${index + 1}.`);
  lines[40] = "x".repeat(4097);
  lines[43] = "😀 We was ready. We was ready.";
  const host = new FakeWord(lines.slice(), 0, true);
  const web = { isCurrent: () => true, canWrite: () => true };
  const session = new ReviewSession(new WordAdapter(host, true, false, null, null, web), checker, "web-document");

  const first = await session.refresh("document");
  assert.deepEqual(first.page, { start: 0, next: 40 });
  assert.deepEqual(host.reads, Array.from({ length: 40 }, (_, index) => index));
  assert.equal(host.trackedCollections.size, 1);
  host.reads = [];

  const second = await session.refresh("document", null, first.page.next);
  assert.deepEqual(second.page, { start: 40, next: 80 });
  assert.equal(second.skipped, 1);
  assert.equal(second.paragraphs[0].id, "41");
  assert.deepEqual(host.reads, Array.from({ length: 40 }, (_, index) => index + 40));
  assert.equal(host.trackedCollections.size, 1);
  assert.equal(host.annotations.size, 0);
  const repeated = second.items.filter(item => item.paragraphNumber === 44 && item.original === "was");
  assert.deepEqual(repeated.map(item => item.start), [6, 20]);
  assert.equal(await session.act(repeated[1], "select", () => true), "selected");
  assert.deepEqual(host.selection, { index: 43, start: 20, end: 23 });
  assert.equal(await session.act(repeated[1], "replace", () => true), "applied");
  assert.deepEqual(host.lines, lines.map((line, index) => index === 43 ? "😀 We was ready. We were ready." : line));
  assert.equal(host.history.length, 1);
  assert.equal(host.history[0].tracking, true);

  const last = await session.refresh("document", null, second.page.next);
  assert.deepEqual(last.page, { start: 80, next: null });
  await session.clear();
  assert.equal(host.tracked.size, 0);
  assert.equal(host.trackedCollections.size, 0);
});

test("Word masks nested field instructions and results without shifting later UTF-16 offsets", async () => {
  const field = "\u0013 IF \u0013 PAGE \u00141\u0015 = 1 \u0014secret 😀\u0015";
  const text = "Page " + field + ". Use teh box.";
  const host = new FakeWord([text]);
  const requests = [];
  const session = localSession(host, async request => {
    requests.push(request.text);
    const result = await checker(request);
    if (request.consistencyOnly) return result;
    const start = text.indexOf("secret");
    const stale = { ...result.suggestions.find(item => item.original === "teh"),
      occurrenceId: "old-field", original: "secret", start, end: start + 6 };
    return { ...result, suggestions: [...result.suggestions, stale] };
  });
  const scope = await session.refresh("document");
  assert.equal(requests.length, 2);
  for (const request of requests) assert.equal(request, text.replace(field, "\ufffc".repeat(field.length)));
  const typo = scope.items.find(item => item.original === "teh");
  assert.ok(!scope.items.some(item => item.occurrenceId === "old-field"));
  assert.equal(typo.start, text.indexOf("teh"));
  assert.equal(typo.text, text);
  assert.equal(typo.displayText, requests[0]);
  await session.clear();
  assert.equal(await session.refresh("improve"), null);
});

test("desktop Word keeps structured text navigable without overwriting fields or controls", async () => {
  for (const kind of ["fieldParagraph", "parentControlParagraph", "nestedControlParagraph"]) {
    const host = new FakeWord(["We was ready. We was ready."]);
    const session = localSession(host);
    const scope = await session.refresh("cursor");
    const item = scope.items.filter(entry => entry.original === "was")[1];
    host[kind] = 0;
    assert.equal(await session.act(item, "replace", () => true), "structured");
    assert.equal(session.scope, scope);
    assert.deepEqual(host.history, []);
    assert.equal(await session.act(item, "select", () => true), "selected");
    assert.deepEqual(host.selection, { index: 0, start: 17, end: 20 });
    host[kind] = null;
    assert.equal(await session.act(item, "replace", () => true), "applied");
    assert.deepEqual(host.lines, ["We was ready. We were ready."]);
    await session.clear();
  }
});

test("Word Online keeps the review available when a write is denied and rejects a changed document", async () => {
  const host = new FakeWord(["We was ready."]);
  let writable = true;
  let sameDocument = true;
  const web = { isCurrent: () => sameDocument, canWrite: () => writable };
  const session = new ReviewSession(new WordAdapter(host, false, false, null, null, web), checker, "web-draft");
  const scope = await session.refresh("document");
  const [item] = scope.items;
  host.syncs = 0;
  host.onSync = () => { if (host.syncs === 4) writable = false; };
  assert.equal(await session.act(item, "replace", () => true), "readonly");
  assert.equal(session.scope, scope);
  assert.equal(host.history.length, 0);

  host.onSync = null;
  writable = true;
  host.fieldParagraph = 0;
  assert.equal(await session.act(item, "replace", () => true), "structured");
  assert.equal(session.scope, scope);
  assert.equal(host.history.length, 0);

  host.fieldParagraph = null;
  sameDocument = false;
  assert.equal(await session.act(item, "replace", () => true), "stale");
  assert.equal(host.history.length, 0);
});

test("two Word contexts isolate review and one accepted edit preserves the tracking mode", async () => {
  const original = "😀 We was ready. We was ready.";
  const hostA = new FakeWord([original], 0, true);
  const hostB = new FakeWord([original]);
  const sessionA = new ReviewSession(new WordAdapter(hostA, false), checker, "window-a");
  const sessionB = new ReviewSession(new WordAdapter(hostB, false), checker, "window-b");
  const [, second] = (await sessionA.refresh()).items;
  await sessionB.refresh();

  assert.equal(await sessionB.act(second, "replace", () => true), "stale");
  const results = await Promise.all([sessionA.act(second, "replace", () => true),
    sessionA.act(second, "replace", () => true)]);
  assert.deepEqual(results, ["applied", "stale"]);
  assert.equal(hostA.lines[0], "😀 We was ready. We were ready.");
  assert.equal(hostB.lines[0], original);
  assert.deepEqual(hostA.history, [{ oldText: original, index: 0, tracking: true }]);
  assert.equal(hostB.history.length, 0);
});

test("a focus change or changed context prevents replacement", async () => {
  const host = new FakeWord(["We was ready."]);
  const session = new ReviewSession(new WordAdapter(host, false), checker, "window-a");
  let [item] = (await session.refresh()).items;
  const guard = () => !host.changedWindow;
  host.syncs = 0;
  host.onSync = () => { if (host.syncs === 4) host.changedWindow = true; };
  assert.equal(await session.act(item, "replace", guard), "stale");
  assert.equal(host.history.length, 0);

  [item] = (await session.refresh()).items;
  host.lines[0] = "Earlier text. We was ready.";
  assert.equal(await session.act(item, "replace", () => true), "stale");
  assert.equal(host.history.length, 0);
});

test("native annotation IDs are scoped, and denied annotations still allow a checked edit", async () => {
  const host = new FakeWord(["We was ready."]);
  const adapter = new WordAdapter(host, true);
  const session = new ReviewSession(adapter, checker, "document-a");
  const ready = await session.refresh();
  assert.equal(ready.annotationState, "available");
  assert.equal(session.annotationClicked("own-0"), ready.items[0]);
  host.annotations.set("other-addin", 0);
  await session.clear();
  assert.deepEqual([...host.annotations.keys()], ["other-addin"]);

  host.denyAnnotations = true;
  const fallback = await session.refresh();
  assert.equal(fallback.annotationState, "unavailable");
  assert.equal(await session.act(fallback.items[0], "replace", () => true), "applied");
  assert.equal(host.lines[0], "We were ready.");
});

test("a superseded checker reply is released without publishing or annotating", async () => {
  const host = new FakeWord(["We was ready."]);
  const session = new ReviewSession(new WordAdapter(host, true), request => {
    session.invalidate();
    return checker(request);
  }, "document-a");
  assert.equal(await session.refresh(), null);
  assert.equal(session.scope, null);
  assert.equal(host.annotations.size, 0);
  assert.equal(host.tracked.size, 0);
});

test("Word keeps the chosen wording on a surviving card and rejects stale or invalid choices", async () => {
  const host = new FakeWord(["We was ready. We was ready."], 0, true);
  const session = new ReviewSession(new WordAdapter(host, false), request => {
    const result = checker(request);
    for (const suggestion of result.suggestions) suggestion.replacements.push("bad\ntext", "were", "had been");
    return result;
  }, "choose-wording");
  const [first, second] = (await session.refresh()).items;
  assert.deepEqual(second.replacements, ["were", "had been"]);
  assert.equal(session.choose(second, 1), true);
  assert.equal(await session.act(first, "dismiss", () => true), "dismissed");
  assert.equal(session.choose(first, 0), false);
  assert.equal(session.scope.items[0].selectedAlternative, 1);
  assert.equal(await session.act(second, "replace", () => true, -1), "unavailable");
  assert.equal(host.history.length, 0);
  assert.equal(await session.act(second, "replace", () => true), "applied");
  assert.equal(host.lines[0], "We was ready. We had been ready.");
  assert.equal(session.choose(second, 0), false);
});

test("Undo dismiss restores the exact Word occurrence, selected wording and inline mark", async () => {
  const host = new FakeWord(["We was ready. We was ready."]);
  const session = new ReviewSession(new WordAdapter(host, true), request => {
    const result = checker(request);
    for (const issue of result.suggestions) issue.replacements.push("had been");
    return result;
  }, "undo-word");
  const scope = await session.refresh();
  const [first, second] = scope.items;
  assert.equal(session.choose(second, 1), true);
  assert.equal(await session.act(second, "dismiss", () => true), "dismissed");
  assert.equal(host.annotations.size, 1);
  const last = session.lastDismissal;
  assert.equal(await session.restore(last, () => false), "stale");
  assert.equal(session.lastDismissal, last);
  assert.equal(await session.restore(last, () => true), "restored");
  assert.equal(await session.restore(last, () => true), "stale");
  assert.deepEqual(scope.items, [first, second]);
  assert.equal(scope.annotationState, "available");
  assert.equal(host.annotations.size, 2);
  assert.equal(session.annotationClicked("own-2"), second);
  assert.equal(host.history.length, 0);
  assert.equal(await session.act(second, "replace", () => true), "applied");
  assert.equal(host.lines[0], "We was ready. We had been ready.");
  await session.clear();
  assert.equal(host.annotations.size, 0);
});

test("Word restores group and individual dismissals in order and drops history on refresh", async () => {
  const host = new FakeWord(["We was ready.", "Send an email.", "Log an email.", "Read an e-mail, then save the e-mail."]);
  const session = new ReviewSession(new WordAdapter(host, false), checker, "undo-group");
  const scope = await session.refresh("document");
  const original = scope.items.slice();
  const group = scope.consistency[0];
  await session.act(original[0], "dismiss", () => true);
  const card = session.lastDismissal;
  await session.actOnConsistency(group, "dismiss", () => true);
  assert.equal(scope.consistency.length, 0);
  assert.equal(await session.restore(card, () => true), "stale");
  assert.equal(await session.restore(session.lastDismissal, () => true), "restored");
  assert.equal(scope.consistency[0], group);
  assert.equal(await session.restore(card, () => true), "restored");
  assert.deepEqual(scope.items, original);
  assert.equal(session.lastDismissal, undefined);
  await session.actOnConsistency(group, "dismiss", () => true);
  const obsolete = session.lastDismissal;
  const fresh = await session.refresh("document");
  assert.equal(await session.restore(obsolete, () => true), "stale");
  assert.equal(fresh.consistency.length, 1);
  assert.equal(host.history.length, 0);
  await session.clear();
});

test("a late annotation reply during undo cannot change the new Word review", async () => {
  const host = new FakeWord(["We was ready."]);
  const adapter = new WordAdapter(host, true);
  const session = new ReviewSession(adapter, checker, "undo-refresh");
  const original = await session.refresh();
  await session.act(original.items[0], "dismiss", () => true);
  let finish;
  const annotate = adapter.annotate.bind(adapter);
  adapter.annotate = () => new Promise(resolve => { finish = resolve; });
  const restoring = session.restore(session.lastDismissal, () => true);
  adapter.annotate = annotate;
  const fresh = await session.refresh();
  const current = fresh.items[0];
  await session.act(current, "dismiss", () => true);
  const latest = session.lastDismissal;
  finish("available");
  assert.equal(await restoring, "stale");
  assert.equal(session.scope, fresh);
  assert.equal(session.lastDismissal, latest);
  assert.equal(fresh.items.length, 0);
  assert.equal(await session.restore(latest, () => true), "restored");
  assert.equal(fresh.items[0], current);
  await session.clear();
  assert.equal(host.annotations.size, 0);
});

test("a restored Word card cannot apply old wording to changed text", async () => {
  const host = new FakeWord(["We was ready."]);
  const session = new ReviewSession(new WordAdapter(host, true), checker, "changed");
  const scope = await session.refresh();
  const item = scope.items[0];
  await session.act(item, "dismiss", () => true);
  host.lines[0] = "They were ready.";
  assert.equal(await session.restore(session.lastDismissal, () => true), "restored");
  assert.equal(scope.annotationState, "partial");
  assert.equal(host.annotations.size, 0);
  assert.equal(await session.act(item, "replace", () => true), "stale");
  assert.equal(host.history.length, 0);
  assert.equal(host.lines[0], "They were ready.");
  await session.clear();
});

test("a ranked clarity alternative preserves the request, deadline and adjacent text in one edit", async () => {
  const before = "Header. In the event that Mira approves, send 12 kits by 9 a.m. in order to meet the deadline. Footer.";
  const host = new FakeWord([before], 0, true);
  const session = new ReviewSession(new WordAdapter(host, false), checker, "window-with-rewrite");
  const item = (await session.refresh()).items.find(item => item.category === "clarity");
  assert.equal(item.replacements[0], "If Mira approves, send 12 kits by 9 a.m. to meet the deadline.");
  assert.equal(item.replacements.length, 2);
  assert.equal(await session.act(item, "replace", () => true, 1), "applied");
  assert.equal(host.lines[0], "Header. If Mira approves, send 12 kits by 9 a.m. in order to meet the deadline. Footer.");
  assert.deepEqual(host.history, [{ oldText: before, index: 0, tracking: true }]);
});

test("mixed Word paragraphs confirm a Japanese rewrite even when Word includes the tracked deletion in Current text", async () => {
  const lines = ["😀 We was ready.", "😀 葵さんは6月15日まで資料を確認することができます。", "我们俩个已经准备好了。"];
  const host = new FakeWord(lines.slice(), 1, true);
  host.reportDeletedText = true;
  const session = new ReviewSession(new WordAdapter(host, false, true), checker, "multilingual-document");
  const scope = await session.refresh("document");
  assert.deepEqual(scope.items.map(item => item.category), ["grammar", "clarity", "grammar"]);
  assert.equal(scope.items[0].start, 6);
  assert.equal(scope.consistency.length, 0);
  assert.equal(await session.act(scope.items[1], "replace", () => true), "applied");
  assert.deepEqual(host.lines, [lines[0], "😀 葵さんは6月15日まで資料を確認できます。", lines[2]]);
  assert.deepEqual(host.history, [{ oldText: lines[1], index: 1, tracking: true }]);
  assert.deepEqual((await session.refresh("document")).items.map(item => item.category), ["grammar", "grammar"]);
});

test("a duplicated paragraph without a tracked deletion stays unconfirmed", async () => {
  const host = new FakeWord(["葵さんは6月15日まで資料を確認することができます。"], 0, true);
  host.reportDeletedText = true;
  host.hideTrackedDeletion = true;
  const session = new ReviewSession(new WordAdapter(host, false, true), checker, "unverified-deletion");
  const [item] = (await session.refresh()).items;
  assert.equal(await session.act(item, "replace", () => true), "unconfirmed");
  assert.equal(host.history.length, 1);
});

test("the Word write paths log a verified proofreading and generative edit, but skip stale edits", async () => {
  const host = new FakeWord(["😀 We was ready.", "The kit is on the desk."]);
  const tracker = new Authorship({ load: () => undefined, save: async () => {} });
  const adapter = new WordAdapter(host, false, true, tracker);
  const session = new ReviewSession(adapter, checker, "authorship-document");
  await tracker.transition("start");
  const [item] = (await session.refresh()).items;
  assert.equal(await session.act(item, "replace", () => true), "applied");
  const text = host.lines[1];
  const rewrite = { paragraph: host.paragraph(1), text, original: text, start: 0, end: text.length,
    replacement: "You’ll find the kit on the desk." };
  assert.equal(await adapter.applyGenerated(rewrite, () => false), "stale");
  assert.equal(await adapter.applyGenerated({ ...rewrite, start: 1 }, () => true), "unavailable");
  assert.equal(await adapter.applyGenerated(rewrite, () => true), "applied");
  await tracker.transition("stop");
  const known = tracker.view.entries.filter(entry => entry.operation);
  assert.deepEqual(known.map(({ kind }) => kind), ["proofreading", "generative"]);
  assert.deepEqual(known[0].ranges, [{ paragraph: "paragraph-0", start: 6, end: 9, inserted: 4 }]);
  assert.deepEqual(known[1].ranges, [{ paragraph: "paragraph-1", start: 0, end: text.length, inserted: rewrite.replacement.length }]);
});

test("one consistency action replaces repeated occurrences in reviewed paragraphs only", async () => {
  const lines = [
    "First delivery: March 1, 2027. Keep the email.",
    "Second delivery: March 5, 2027. Send an email.",
    "Third delivery: March 11, 2027. Keep an email.",
    "Fourth delivery: 2027-03-16. Backup: 2027-03-16. Send an e-mail.",
    "Final delivery: 2027-03-22. Save the e-mail.",
    ...Array.from({ length: 37 }, (_, i) => `Appendix paragraph ${i}.`),
    "Outside the reviewed portion: 2027-03-24. Save the e-mail.",
  ];
  const host = new FakeWord(lines.slice(), 4, true);
  const session = new ReviewSession(new WordAdapter(host, false), checker, "document-with-conventions");
  const scope = await session.refresh("document");
  assert.equal(scope.truncated, true);
  assert.equal(scope.scanned, 40);
  assert.equal(scope.paragraphs.length, 40);
  assert.deepEqual(host.reads, Array.from({ length: 40 }, (_, i) => i));
  const group = scope.consistency.find(item => item.label === "Date format");
  assert.deepEqual(group.changes.map(item => [item.paragraphNumber, item.original, item.replacement]), [
    [4, "2027-03-16", "March 16, 2027"],
    [4, "2027-03-16", "March 16, 2027"],
    [5, "2027-03-22", "March 22, 2027"],
  ]);
  const results = await Promise.all([session.actOnConsistency(group, "replace", () => true),
    session.actOnConsistency(group, "replace", () => true)]);
  assert.deepEqual(results, ["applied", "stale"]);
  assert.equal(host.lines[3], "Fourth delivery: March 16, 2027. Backup: March 16, 2027. Send an e-mail.");
  assert.equal(host.lines[4], "Final delivery: March 22, 2027. Save the e-mail.");
  assert.equal(host.lines.at(-1), lines.at(-1));
  assert.equal(host.history.length, 3);
  assert(host.history.every(change => change.tracking));
  const checkedAgain = await session.refresh("document");
  assert(!checkedAgain.consistency.some(group => group.label === "Date format"));
  assert(checkedAgain.consistency.some(group => group.label === "Email spelling"));
});

test("a changed context paragraph or missing range aborts every consistency edit before dispatch", async () => {
  const host = new FakeWord(["Send an email.", "Log an email.", "Read an e-mail, then save the e-mail."]);
  const session = new ReviewSession(new WordAdapter(host, false), checker, "document-with-conflict");
  let group = (await session.refresh("document")).consistency[0];
  assert.equal(group.label, "Email spelling");
  host.lines[1] = "Log a call.";
  assert.equal(await session.actOnConsistency(group, "replace", () => true), "stale");
  assert.equal(host.history.length, 0);

  host.lines[1] = "Log an email.";
  group = (await session.refresh("document")).consistency[0];
  host.hideSearchIndex = 2;
  assert.equal(await session.actOnConsistency(group, "replace", () => true), "unavailable");
  assert.equal(host.history.length, 0);
});
