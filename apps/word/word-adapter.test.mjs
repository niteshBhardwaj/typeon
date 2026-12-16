import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import test from "node:test";
import { Authorship } from "./authorship.mjs";
import { FakeWord } from "./fake-word.mjs";
import { ReviewSession, createReviewChecker } from "./review.mjs";
import { WordAdapter } from "./word-adapter.mjs";

const fixture = JSON.parse(await readFile(new URL("../../fixtures/agreement.json", import.meta.url)));
const current = () => true;

test("desktop protection gates review writes, rechecks before dispatch and permits tracked revisions", async () => {
  const host = new FakeWord(["teh box"]);
  const protection = {};
  const adapter = new WordAdapter(host, false, false, null, null, null, current, protection);
  const item = change(host, 0, 0, 3, "the");
  for (const mode of ["cursor", "improve", "document"]) {
    host.protectionType = "AllowOnlyReading";
    assert.ok(await adapter.capture(current, mode));
    assert.equal(adapter.canWrite(), false);
    assert.equal(await adapter.edit(item, current), "readonly");
    host.protectionType = "NoProtection";
    await adapter.capture(current, mode);
    assert.equal(adapter.canWrite(), true);
    host.protectionType = "AllowOnlyComments";
    assert.equal(await adapter.edit(item, current), "readonly");
    assert.deepEqual(host.history, []);
  }
  host.protectionType = "AllowOnlyRevisions";
  await adapter.capture(current);
  assert.equal(await adapter.edit(item, current), "applied");
});

test("a superseded protection response cannot enable editing or read draft text", async () => {
  const host = new FakeWord(["We was ready."]);
  const protection = { blocked: true };
  const adapter = new WordAdapter(host, true, false, null, null, null, current, protection);
  let active = true;
  host.onSync = () => { active = false; };
  await adapter.refreshProtection(() => active);
  assert.equal(adapter.canWrite(), false);
  await adapter.refreshProtection(current);
  assert.equal(adapter.canWrite(), true);
  assert.deepEqual(host.reads, []);
});

test("Word skips underlines when protection changes after capture", async () => {
  const host = new FakeWord(["We was ready."]);
  const adapter = new WordAdapter(host, true, false, null, null, null, current, {});
  const session = new ReviewSession(adapter, request => {
    host.protectionType = "AllowOnlyReading";
    return { ...request, suggestions: [
      { occurrenceId: "agreement", category: "grammar", start: 3, end: 6, original: "was", replacements: ["were"] },
    ] };
  }, "protected");
  const scope = await session.refresh();
  assert.equal(scope.items.length, 1);
  assert.equal(host.annotations.size, 0);
  assert.equal(adapter.canWrite(), false);
  await session.clear();
});

test("older Word insert failures differ from a lost reply after dispatch", async () => {
  for (const location of ["Range.insertText", "Unknown"]) {
    const host = new FakeWord(["teh box"]);
    host.onSync = () => {
      if (host.syncs === 5) throw { code: "GeneralException", debugInfo: { errorLocation: location } };
    };
    const adapter = new WordAdapter(host, false);
    assert.equal(await adapter.edit(change(host, 0, 0, 3, "the"), current),
      location === "Range.insertText" ? "insertFailed" : "unconfirmed");
    assert.deepEqual(host.history, []);
  }
});

function change(host, index, start, end, replacement) {
  const text = host.lines[index];
  return { text, paragraph: host.paragraph(index), start, end, original: text.slice(start, end), replacement };
}

test("Word resolves repeated typos once per paragraph and verifies every target independently", async () => {
  const text = "😀 " + "teh box. ".repeat(24);
  const host = new FakeWord([text, text]);
  const adapter = new WordAdapter(host, false);
  const paragraphs = [0, 1].map(index => ({ text, paragraph: host.paragraph(index) }));
  const changes = paragraphs.flatMap(({ paragraph }, index) =>
    [...text.matchAll(/teh/g)].filter((_, n) => n % 2 === index).map(({ index: start }) =>
      ({ paragraph, text, original: "teh", start, end: start + 3, replacement: "the" })));
  assert.equal(await adapter.editGroup(changes.reverse(), { paragraphs }, current), "applied");
  assert.deepEqual(host.lines, ["😀 " + "the box. teh box. ".repeat(12), "😀 " + "teh box. the box. ".repeat(12)]);
  assert.equal(host.history.length, 24);
  assert.deepEqual(host.searches.map(search => search.index).sort(), [0, 1]);
});

test("invalid or overlapping Word edits abort the entire group before any writes", async () => {
  for (const invalid of [
    { start: 4, end: 6, original: "as" },
    { start: 3, end: 6, original: "was" },
    { start: 1, end: 6, original: "e was" },
    { start: 0, end: 2, original: "We", replacement: "us\0" },
    { start: 0, end: 2, original: "We", replacement: "\udc00" },
  ]) {
    const host = new FakeWord(["We was ready.", "We was here."]);
    const adapter = new WordAdapter(host, false);
    const first = change(host, 0, 3, 6, "were");
    const other = change(host, 1, 3, 6, "were");
    const result = await adapter.editGroup([other, first, { ...first, ...invalid }], { paragraphs: [first, other] }, current);
    assert.equal(result, "unavailable");
    assert.deepEqual(host.history, []);
    assert.deepEqual(host.lines, ["We was ready.", "We was here."]);
  }
});

test("Word accepts adjacent ranges and independent paragraphs regardless of input order", async () => {
  const host = new FakeWord(["😀 tehteh", "😀 teh"], 0, true);
  const adapter = new WordAdapter(host, false);
  const left = change(host, 0, 3, 6, "a");
  const right = { ...left, start: 6, end: 9, replacement: " word" };
  const second = change(host, 1, 3, 6, "the");
  assert.equal(await adapter.editGroup([left, second, right], { paragraphs: [left, second] }, current), "applied");
  assert.deepEqual(host.lines, ["😀 a word", "😀 the"]);
  assert.ok(host.history.every(entry => entry.tracking));
});

test("shuffled Word batches match direct text replacement and reject an extra overlapping edit", async () => {
  // Keep cases reproducible. The reference replaces all occurrences in one
  // pass, independently of how the adapter locates ranges and orders writes.
  let seed = 14229;
  function next(limit) {
    seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
    return Math.floor(seed / 2 ** 32 * limit);
  }
  const pick = values => values[next(values.length)];
  for (let run = 0; run < 1000; run++) {
    const lines = Array.from({ length: 2 + next(3) }, () =>
      Array.from({ length: 1 + next(4) }, () => pick(["🪄 ", "e\u0301 ", "here ", "«", "あ", " "]) + "teh").join(" ") + ".");
    const host = new FakeWord([...lines], 0, run % 2 === 1);
    const adapter = new WordAdapter(host, false);
    const paragraphs = lines.map((text, i) => ({ text, paragraph: host.paragraph(i) }));
    const changes = [];
    const expected = lines.map((text, i) => text.replace(/teh/g, (original, start) => {
      const replacement = pick(["the", "", "🪄", "the end", "é", "e\u0301", "가을"]);
      changes.push({ ...paragraphs[i], start, end: start + original.length, original, replacement });
      return replacement;
    }));
    for (let j = changes.length - 1; j > 0; j--) {
      const i = next(j + 1);
      [changes[i], changes[j]] = [changes[j], changes[i]];
    }
    const item = pick(changes);
    const overlap = { ...item, start: item.start + 1, original: "eh", replacement: "x" };
    assert.equal(await adapter.editGroup([...changes, overlap], { paragraphs }, current), "unavailable");
    assert.equal(host.syncs, 0);
    assert.deepEqual(host.lines, lines);
    assert.equal(await adapter.editGroup(changes, { paragraphs }, current), "applied", "Batch " + run);
    assert.deepEqual(host.lines, expected, "Batch " + run);
    assert.equal(host.history.length, changes.length);
    assert.ok(host.history.every(entry => entry.tracking === host.trackChanges));
  }
});

test("an incomplete Word snapshot or an unrecognized action cannot trigger a host edit", async () => {
  const host = new FakeWord(["We was ready."]);
  const adapter = new WordAdapter(host, false);
  const item = change(host, 0, 3, 6, "were");
  assert.equal(await adapter.edit(item, current, "unknown"), "unavailable");
  assert.equal(await adapter.edit(null, current), "unavailable");
  assert.equal(await adapter.editGroup([item], undefined, current), "unavailable");
  assert.equal(await adapter.editGroup([item], {}, current), "unavailable");
  assert.equal(await adapter.editGroup([item], { paragraphs: [{ paragraph: item.paragraph }] }, current), "unavailable");
  assert.equal(await adapter.editGroup([], { paragraphs: [item] }, current), "unavailable");
  assert.equal(host.syncs, 0);
});

test("Word rejects split emoji and malformed generated text before invoking the host", async () => {
  const host = new FakeWord(["😀 Draft."]);
  const adapter = new WordAdapter(host, false);
  const whole = change(host, 0, 0, 2, "🌱");
  for (const item of [change(host, 0, 0, 1, "a"), change(host, 0, 1, 2, "b"),
    ...["\ud800", "x\0", "hi\u0007", "\udc00", "a\u2029b"].map(replacement => ({ ...whole, replacement }))]) {
    assert.equal(await adapter.applyGenerated(item, current), "unavailable");
  }
  assert.equal(host.syncs, 0);
  assert.equal(await adapter.applyGenerated(whole, current), "applied");
  assert.equal(host.lines[0], "🌱 Draft.");
});

test("restoring actual adapter marks preserves other add-ins and verifies changed paragraphs before editing", async () => {
  const host = new FakeWord(["We was ready.", "We was late."]);
  const adapter = new WordAdapter(host, true);
  host.annotations.set("unrelated", 0);
  const session = new ReviewSession(adapter, request => ({ ...request, suggestions: [
    { occurrenceId: "same", category: "grammar", start: 3, end: 6, original: "was", replacements: ["were"] },
  ] }), "adapter");
  const scope = await session.refresh();
  const [first, second] = scope.items;
  assert.equal(host.annotations.size, 3);
  for (const item of [first, second]) await session.act(item, "dismiss", current);
  host.lines[1] = "They were late.";
  assert.equal(await session.restore(session.lastDismissal, current, true), "restored");
  assert.equal(scope.annotationState, "partial");
  assert.deepEqual([...scope.annotations.values()], [first]);
  assert.equal(await session.act(second, "replace", current), "stale");
  await session.clear();
  assert.deepEqual([...host.annotations.keys()], ["unrelated"]);
  assert.equal(host.tracked.size, 0);
  assert.equal(host.history.length, 0);
});

test("cleanup batches only this review's marks, including partially removed and capped groups", async () => {
  for (const count of [1, 2, 4, 8, 24]) {
    const host = new FakeWord(Array(count).fill("teh ".repeat(24 / count + 1)));
    const paragraphs = host.lines.map((text, i) => ({ text, paragraph: host.paragraph(i) }));
    const items = paragraphs.flatMap(p => [...p.text.matchAll(/teh/g)].map(({ index }) =>
      ({ ...p, start: index, end: index + 3 })));
    const scope = { paragraphs, annotations: new Map() };
    const adapter = new WordAdapter(host, true);
    for (let i = 0; i < count; i++) host.annotations.set("other-" + i, i);
    const unrelated = new Map(host.annotations);
    assert.equal(await adapter.annotate(scope, items, current), "partial");
    assert.equal(scope.annotations.size, 24);
    host.annotations.delete("own-1");
    host.syncs = 0;
    await adapter.removeAnnotations(scope);
    assert.equal(host.syncs, 2);
    assert.deepEqual(host.annotations, unrelated);
    assert.equal(scope.annotations.size, 0);
    await adapter.removeAnnotations(scope);
    assert.equal(host.syncs, 2);
  }
});

test("one missing Word paragraph does not prevent other marks from being released", async () => {
  const host = new FakeWord(["teh", "teh"]);
  const adapter = new WordAdapter(host, true);
  const items = [0, 1].map(i => change(host, i, 0, 3, "the"));
  const scope = { paragraphs: items, annotations: new Map() };
  assert.equal(await adapter.annotate(scope, items, current), "available");
  host.annotations.set("unrelated", 1);
  host.annotations.delete("own-0");
  items[0].paragraph.getAnnotations = () => { throw new Error("Deleted paragraph"); };
  await adapter.removeAnnotations(scope);
  assert.deepEqual([...host.annotations.keys()], ["unrelated"]);
  assert.equal(scope.annotations.size, 0);
});

test("ambiguous annotation replies fall back to the list without deleting unrelated IDs", async () => {
  for (const ids of [["other", "extra"], [null], [""], ["other", "other"]]) {
    const host = new FakeWord(["teh"]);
    const adapter = new WordAdapter(host, true);
    const item = change(host, 0, 0, 3, "the");
    const scope = { paragraphs: [item], annotations: new Map() };
    host.annotations.set("other", 0);
    item.paragraph.insertAnnotations = () => ({ value: ids });
    assert.equal(await adapter.annotate(scope, [item], current), "unavailable");
    assert.equal(scope.annotations.size, 0);
    assert.deepEqual([...host.annotations.keys()], ["other"]);
  }
});

test("cleanup checks paragraph identity and ownership again after the host read", async () => {
  const host = new FakeWord(["teh", "teh"]);
  const adapter = new WordAdapter(host, true);
  const items = [0, 1].map(i => change(host, i, 0, 3, "the"));
  const scope = { paragraphs: items, annotations: new Map() };
  await adapter.annotate(scope, items, current);
  host.annotations.set("own-1", 0);
  host.onSync = () => scope.annotations.delete("own-0");
  await adapter.removeAnnotations(scope);
  assert.deepEqual([...host.annotations.keys()], ["own-0", "own-1"]);
  assert.equal(scope.annotations.size, 0);
});

test("Word checker rejects pending work on label changes and recovers from a failed dispatch", async () => {
  let notify;
  const access = { signal: {}, onChanged(callback) { notify = callback; } };
  const workers = [];
  const analyze = createReviewChecker(access, () => {
    const worker = {
      terminate() { this.stopped = true; },
      postMessage() { if (workers.length === 2) throw new Error("dispatch failed"); },
    };
    workers.push(worker);
    return worker;
  });
  const pending = analyze(fixture.request);
  access.signal = null;
  notify("restricted");
  await assert.rejects(pending, { name: "SensitivityDenied" });
  await assert.rejects(analyze(fixture.request), { name: "SensitivityDenied" });
  assert.equal(workers.length, 1);
  assert.equal(workers[0].stopped, true);
  access.signal = {};
  notify("allowed");
  await assert.rejects(analyze(fixture.request), /dispatch failed/);
  assert.equal(workers[1].stopped, true);
  const next = analyze(fixture.request);
  workers[2].onmessageerror();
  await assert.rejects(next, /worker stopped/);
  assert.equal(workers[2].stopped, true);
});

test("Word Online continues the next section at the paragraph that exceeded the text budget", async () => {
  const host = new FakeWord(Array.from({ length: 12 }, () => "x".repeat(3800)));
  const web = { isCurrent: () => true, canWrite: () => true };
  const session = new ReviewSession(new WordAdapter(host, false, false, null, null, web),
    request => ({ ...request, suggestions: [] }), "bounded-web-document");
  const first = await session.refresh("document");
  assert.equal(first.paragraphs.length, 8);
  assert.deepEqual(first.page, { start: 0, next: 8 });
  const second = await session.refresh("document", null, first.page.next);
  assert.deepEqual(second.paragraphs.map(item => item.id), ["8", "9", "10", "11"]);
  assert.deepEqual(second.page, { start: 8, next: null });
  await session.clear();
});

test("Word paragraph events do not attribute clipboard payloads or claim a pasted source", async () => {
  const tracked = new Map();
  const event = name => ({ add: callback => tracked.set(name, callback) });
  const word = { run: callback => callback({ sync: async () => {}, document: {
    onParagraphAdded: event("added"), onParagraphChanged: event("changed"), onParagraphDeleted: event("deleted"),
  } }) };
  const authorship = new Authorship({ load: () => undefined, save: async () => {} });
  const adapter = new WordAdapter(word, false, true, authorship);
  await adapter.listenForAuthorship();
  await authorship.transition("start");
  for (const claimedOrigin of ["human", "browser", "AI"]) {
    tracked.get("changed")({ source: "Local", uniqueLocalIds: ["fixture"], claimedOrigin,
      get clipboardData() { throw new DOMException("Clipboard access denied", "NotAllowedError"); } });
  }
  tracked.get("added")({ source: "AI", uniqueLocalIds: ["fixture"] });
  await authorship.transition("stop");
  const observations = authorship.view.entries.slice(1, -1);
  assert.deepEqual(observations.map(({ kind, event, source, paragraphs }) => [kind, event, source, paragraphs]), [
    ["unknown", "changed", "local", 1], ["unknown", "changed", "local", 1], ["unknown", "changed", "local", 1],
    ["unknown", "added", "unknown", 1],
  ]);
  assert(observations.every(entry => !Object.hasOwn(entry, "clipboardData") && !Object.hasOwn(entry, "claimedOrigin")));
});
