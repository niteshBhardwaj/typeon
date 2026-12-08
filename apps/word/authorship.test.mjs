import assert from "node:assert/strict";
import test from "node:test";
import { Authorship, wordHistoryStore } from "./authorship.mjs";
import { managedAuthorshipLookup } from "./managed-authorship-proxy.mjs";

function fixture(initial, save = () => {}, permitted) {
  let value = initial;
  let count = 0;
  const model = new Authorship({ load: () => value, save: async snapshot => { await save(snapshot); value = snapshot; } },
    undefined, () => "2026-11-27T12:00:00.000Z", () => `id-${++count}`, permitted);
  return { model, saved: () => value };
}

test("managed Authorship ignores events after expiry and records a gap after reauthorization", async () => {
  let allowed = false;
  const { model } = fixture(undefined, undefined, () => allowed);
  assert.equal(await model.transition("start"), false);
  allowed = true;
  assert.equal(await model.transition("start"), true);
  const apply = model.beginOperation("proofreading");
  allowed = false;
  model.observeWord("changed", "Local", ["denied"]);
  apply([{ paragraph: "denied", start: 0, end: 1, inserted: 1 }]);
  assert.equal(model.view.count, 1);
  model.suspend();
  allowed = true;
  assert.equal(await model.transition("start"), true);
  assert.deepEqual(model.view.entries.map(entry => entry.kind), ["preexisting", "unobserved"]);
});

test("managed Authorship policy looks up only a valid account at the configured origin", async () => {
  const key = "k".repeat(43);
  const permit = { account: "editor", deployment: 1, excludedApps: [], disabled: 2, lifetimeSeconds: 60 };
  let reply = permit;
  let status = 200;
  const lookup = managedAuthorshipLookup("https://policy.example", async (url, request) => {
    assert.equal(url.href, "https://policy.example/v1/managed-policy/editor");
    assert.equal(request.headers.Authorization, "Bearer " + key);
    assert.equal(request.redirect, "error");
    return Response.json(reply, { status });
  });
  const authorization = "Bearer editor." + key;
  assert.equal(await lookup("Bearer unknown.invalid"), null);
  assert.deepEqual(await lookup(authorization), permit);
  for (const policy of [{ ...permit, disabled: 4 }, { ...permit, deployment: 2 },
    { ...permit, excludedApps: ["WINWORD.EXE"] }, { ...permit, account: "other" }]) {
    reply = policy;
    assert.equal(await lookup(authorization), null);
  }
  status = 503;
  await assert.rejects(lookup(authorization), /unavailable/);
});

test("opt-in, pause, stop and deletion are isolated across two documents", async () => {
  const a = fixture();
  const b = fixture();
  a.model.observeWord("changed", "Local", ["untracked"]);
  assert.equal(a.model.view.count, 0);
  assert.equal(a.model.beginOperation("proofreading"), null);
  await a.model.transition("start");
  a.model.observeWord("changed", "Local", ["local-edit"]);
  a.model.observeWord("added", "Remote", ["coauthor"]);
  await a.model.transition("pause");
  a.model.observeWord("changed", "Local", ["while-paused"]);
  assert.equal(a.model.beginOperation("generative"), null);
  await b.model.transition("start");
  b.model.observeWord("deleted", "Local", ["document-b"]);
  await a.model.transition("resume");
  await a.model.transition("stop");
  await b.model.transition("stop");
  assert.deepEqual(a.saved().entries.map(({ kind }) => kind), ["preexisting", "unknown", "unknown", "pause", "resume", "stop"]);
  assert.deepEqual(a.saved().entries.slice(1, 3).map(({ source }) => source), ["local", "remote"]);
  assert.deepEqual(b.saved().entries.map(({ kind }) => kind), ["preexisting", "unknown", "stop"]);
  await a.model.transition("delete");
  assert.equal(a.saved(), undefined);
  assert.equal(b.saved().count, 3);
});

test("only confirmed operations from the active session record spans without text", async () => {
  const { model, saved } = fixture();
  await model.transition("start");
  const ranges = [{ paragraph: "paragraph", start: 6, end: 9, inserted: 4, original: "was", replacement: "were" }];
  const proofread = model.beginOperation("proofreading");
  proofread(ranges);
  proofread(ranges);
  const stale = model.beginOperation("generative");
  await model.transition("pause");
  await model.transition("resume");
  stale(ranges);
  model.beginOperation("generative")(ranges);
  await model.transition("stop");
  const known = saved().entries.filter(entry => entry.operation);
  assert.deepEqual(known.map(entry => entry.kind), ["proofreading", "generative"]);
  assert.deepEqual(known.map(entry => entry.ranges[0]), [0, 1].map(() => ({ paragraph: "paragraph", start: 6, end: 9, inserted: 4 })));
  assert.notEqual(known[0].operation, known[1].operation);
});

test("reopening does not silently resume recording and preserves the unknown gap", async () => {
  const first = fixture();
  await first.model.transition("start");
  const reopened = fixture(first.saved());
  assert.equal(reopened.model.view.interrupted, true);
  assert.equal(reopened.model.view.phase, "stopped");
  reopened.model.observeWord("changed", "Local", ["before-opt-in"]);
  await reopened.model.transition("start");
  await reopened.model.transition("stop");
  assert.deepEqual(reopened.saved().entries.map(entry => entry.kind), ["preexisting", "unobserved", "stop"]);
});

test("an Office save conflict stops recording and a stale writer cannot overwrite history", async () => {
  const ops = [];
  const store = wordHistoryStore({ get: () => null, set: (...args) => ops.push(args), remove: () => {},
    saveAsync: (options, complete) => { ops.push(options); complete({ status: "failed" }); } });
  const model = new Authorship(store);
  assert.equal(await model.transition("start"), false);
  assert.equal(model.view.failure, true);
  assert.equal(model.view.phase, "stopped");
  assert.equal(await model.transition("start"), false);
  assert.deepEqual(ops[1], { overwriteIfStale: false });
});

test("deleting an Authorship history removes only the add-in’s history setting", async () => {
  const values = new Map([["another-setting", "keep"]]);
  const flushed = [];
  const store = wordHistoryStore({ get: key => values.get(key), set: (key, value) => values.set(key, value),
    remove: key => values.delete(key), saveAsync: (_options, complete) => {
      flushed.push([...values.keys()]);
      complete({ status: "succeeded" });
    } });
  const model = new Authorship(store);
  await model.transition("start");
  assert.equal(await model.transition("delete"), false);
  await model.transition("stop");
  assert.equal(await model.transition("delete"), true);
  assert.deepEqual(flushed, [["another-setting", "typeon.authorship.v1"],
    ["another-setting", "typeon.authorship.v1"], ["another-setting"]]);
  assert.equal(model.view.count, 0);
});
