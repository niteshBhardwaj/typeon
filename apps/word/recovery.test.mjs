import assert from "node:assert/strict";
import test from "node:test";
import { ReviewSession } from "./review.mjs";

// The session owns the review decisions. These tests can run without Office
// or a compiled checker and deliberately do not assess correction accuracy.
async function review({ malformed = false } = {}) {
  const text = "😀 We was ready. We was late. Send an e-mail.";
  const marks = [];
  const adapter = {
    async capture() {
      return { mode: "document", paragraphs: [{ id: "0", text, paragraph: {} }], annotations: new Map() };
    },
    async annotate(scope, items) {
      marks.push(items);
      for (const item of items) scope.annotations.set(item.key, item);
      return "available";
    },
    async removeAnnotations(scope, item) { scope.annotations.delete(item.key); },
    async release(scope) { scope.annotations.clear(); },
    async edit() { assert.fail("restoring a dismissal must never edit the document"); },
    async editGroup() { assert.fail("restoring a group must never edit the document"); },
  };
  function analyze(request) {
    const suggestions = request.consistencyOnly ? [{
      occurrenceId: "email", ruleId: "consistency.email-hyphenation", category: "consistency",
      start: text.indexOf("e-mail"), end: text.indexOf("e-mail") + 6, original: "e-mail", replacements: ["email"],
    }] : [...text.matchAll(/was/g)].map(({ index }) => ({
      occurrenceId: "agreement:" + index, category: "grammar", start: index, end: index + 3,
      original: "was", replacements: ["were", "had been"],
    }));
    if (malformed) {
      suggestions.push({ ...suggestions[0] });
      suggestions[0].replacements.push("x".repeat(4097), "broken\ud800");
    }
    return { ...request, suggestions, language: "en" };
  }
  const session = new ReviewSession(adapter, analyze, "offline");
  const scope = await session.refresh("document");
  return { adapter, marks, session, scope };
}

const focused = () => true;

test("Word restores all lists and chosen wording with one annotation request and no edits", async () => {
  const { session, scope, marks } = await review();
  const [first, second] = scope.items;
  const [group] = scope.consistency;
  session.choose(second, 1);
  await session.act(first, "dismiss", focused);
  await session.actOnConsistency(group, "dismiss", focused);
  await session.act(second, "dismiss", focused);
  const last = session.lastDismissal;
  assert.equal(await session.restore(last, focused, true), "restored");
  assert.deepEqual(scope.items, [first, second]);
  assert.deepEqual(scope.consistency, [group]);
  assert.equal(second.selectedAlternative, 1);
  assert.equal(marks.length, 2);
  assert.equal(scope.annotations.size, 2);
  assert.equal(scope.annotationState, "available");
  assert.equal(session.lastDismissal, undefined);
  assert.equal(await session.restore(last, focused, true), "stale");
  assert.ok(session.choose(first, 1));
  assert.equal(await session.actOnConsistency(group, "dismiss", focused), "dismissed");
});

test("loss of Word focus while restoring removes late marks and keeps the undo available", async () => {
  const { adapter, session, scope } = await review();
  const [first, second] = scope.items;
  await session.act(first, "dismiss", focused);
  const last = session.lastDismissal;
  let focus = true;
  const annotate = adapter.annotate;
  adapter.annotate = async (...args) => {
    focus = false;
    return annotate(...args);
  };
  assert.equal(await session.restore(last, () => focus), "stale");
  assert.equal(session.lastDismissal, last);
  assert.deepEqual(scope.items, [second]);
  assert.deepEqual([...scope.annotations.values()], [second]);
  adapter.annotate = annotate;
  assert.equal(await session.restore(last, focused), "restored");
  assert.deepEqual(scope.items, [first, second]);
});

test("a repeated Word restore and a later review cannot share pending marks or history", async () => {
  const { adapter, session, scope } = await review();
  for (const item of scope.items) await session.act(item, "dismiss", focused);
  const last = session.lastDismissal;
  const annotate = adapter.annotate;
  let finish;
  adapter.annotate = (...args) => new Promise(resolve => { finish = () => resolve(annotate(...args)); });
  const pending = session.restore(last, focused, true);
  assert.equal(await session.restore(last, focused, true), "stale");
  adapter.annotate = annotate;
  const fresh = await session.refresh("document");
  await session.act(fresh.items[0], "dismiss", focused);
  const current = session.lastDismissal;
  finish();
  assert.equal(await pending, "stale");
  assert.equal(session.lastDismissal, current);
  assert.equal(scope.annotations.size, 0);
  assert.equal(fresh.annotations.size, 1);
  assert.equal(await session.restore(current, focused), "restored");
});

test("duplicate Word IDs and unusable alternatives cannot create extra edits", async () => {
  const { scope } = await review({ malformed: true });
  assert.equal(scope.items.length, 2);
  assert.deepEqual(scope.items[0].replacements, ["were", "had been"]);
  assert.equal(scope.consistency[0].changes.length, 1);
});

test("Word can restore cards as a list when inline marks become unavailable", async () => {
  const { adapter, session, scope } = await review();
  const original = scope.items.slice();
  for (const item of original) await session.act(item, "dismiss", focused);
  adapter.annotate = async () => "unavailable";
  assert.equal(await session.restore(session.lastDismissal, focused, true), "restored");
  assert.equal(scope.annotationState, "unavailable");
  assert.deepEqual(scope.items, original);
  assert.equal(scope.annotations.size, 0);
  assert.ok(session.choose(original[1], 1));
  assert.equal(session.lastDismissal, undefined);
});
