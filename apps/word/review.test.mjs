import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import test from "node:test";
import { openChecker } from "./checker.mjs";
import { ReviewSession, createReviewChecker } from "./review.mjs";
import { WordAdapter } from "./word-adapter.mjs";
import { Authorship } from "./authorship.mjs";

const checker = await openChecker(await readFile(new URL("./dist/writing_engine.wasm", import.meta.url)));
const fixture = JSON.parse(await readFile(new URL("../../fixtures/agreement.json", import.meta.url)));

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

class FakeWord {
  reads = [];
  tracked = new Set();
  trackedCollections = new Set();
  history = [];
  pending = [];
  annotations = new Map();
  nextAnnotation = 0;
  CritiqueColorScheme = { red: "Red" };
  syncs = 0;

  constructor(lines, cursor = 0, trackChanges = false) {
    this.lines = lines;
    this.cursor = cursor;
    this.trackChanges = trackChanges;
  }

  async run(object, callback = object) {
    const paragraphs = {
      getFirstOrNullObject: () => this.paragraph(0),
      load: ({ $skip, $top }) => {
        paragraphs.items = this.lines.slice($skip, $skip + $top).map((_, index) => this.paragraph($skip + index));
      },
      track: () => this.trackedCollections.add(paragraphs),
      untrack: () => this.trackedCollections.delete(paragraphs),
    };
    return callback({
      document: {
        body: { paragraphs },
        getSelection: () => ({ paragraphs: { getFirstOrNullObject: () => this.paragraph(this.cursor) } }),
      },
      sync: async () => {
        this.syncs++;
        this.onSync?.();
        for (const operation of this.pending.splice(0)) operation();
      },
    });
  }

  paragraph(index) {
    return {
      uniqueLocalId: `paragraph-${index}`,
      load() {},
      isNullObject: index < 0 || index >= this.lines.length,
      parentBody: { type: "MainDoc", load() {} },
      getPreviousOrNullObject: () => this.paragraph(index - 1),
      getNextOrNullObject: () => this.paragraph(index + 1),
      getRange: () => {
        const range = this.range(index);
        const change = this.reportDeletedText && this.history.findLast(edit => edit.index === index && edit.tracking);
        if (change) {
          range.getReviewedText = () => ({ value: this.lines[index] + change.oldText });
        }
        range.getTrackedChanges = () => ({ load() {}, items: !change || this.hideTrackedDeletion ? [] : [
          { type: "Added", text: this.lines[index] }, { type: "Deleted", text: change.oldText },
        ] });
        return range;
      },
      track: () => this.tracked.add(index),
      untrack: () => this.tracked.delete(index),
      insertAnnotations: ({ critiques }) => {
        if (this.denyAnnotations) throw new Error("No annotation service");
        const ids = critiques.map(() => `own-${this.nextAnnotation++}`);
        ids.forEach(id => this.annotations.set(id, index));
        return { value: ids };
      },
      getAnnotations: () => ({ load() {}, items: [...this.annotations].filter(([, i]) => i === index)
        .map(([id]) => ({ id, delete: () => this.annotations.delete(id) })) }),
    };
  }

  range(index, start = 0, end) {
    const host = this;
    const text = () => host.lines[index].slice(start, end);
    const notFound = { isNullObject: true, load() {} };
    return {
      end,
      get text() { return text(); },
      load() {},
      getReviewedText() { host.reads.push(index); return { value: text() }; },
      getRange: location => this.range(index, location === "Start" ? start : end, location === "Start" ? start : end),
      expandTo: other => this.range(index, start, other.end),
      parentContentControlOrNullObject: notFound,
      contentControls: { getFirstOrNullObject: () => notFound },
      fields: { getFirstOrNullObject: () => ({ isNullObject: this.fieldParagraph !== index, load() {} }) },
      select: () => { this.pending.push(() => { this.selection = { index, start, end }; }); },
      search: original => {
        original = original.replaceAll("^^", "^");
        const items = [];
        for (let offset = text().indexOf(original); offset >= 0; offset = text().indexOf(original, offset + original.length)) {
          if (index !== this.hideSearchIndex) items.push(this.range(index, start + offset, start + offset + original.length));
        }
        return { load() {}, items };
      },
      insertText: replacement => {
        this.pending.push(() => {
          const oldText = this.lines[index];
          this.history.push({ oldText, index, tracking: this.trackChanges });
          this.lines[index] = oldText.slice(0, start) + replacement + oldText.slice(end);
        });
        return { ...this.range(index, start, start + replacement.length),
          paragraphs: { getFirst: () => this.paragraph(index) } };
      },
    };
  }
}
