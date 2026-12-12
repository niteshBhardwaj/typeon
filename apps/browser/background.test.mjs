import { readFile } from "node:fs/promises";
import assert from "node:assert/strict";
import test from "node:test";
import "./policy.js";

const origin = "https://editor.example:4040";
const sender = { url: origin + "/document", tab: { id: 7 }, frameId: 0 };
const access = { type: "typeon-access", policyKey: TypeOnBrowserPolicy.managedPolicy({}).key };
const check = { ...access, type: "typeon-check", text: "We was ready.", revision: 1 };

async function background(t) {
  const state = { permitted: true, loaded: 0, managed: {} };
  let receive;
  globalThis.browser = {
    runtime: {
      getURL: file => new URL("dist/chromium/" + file, import.meta.url),
      onMessage: { addListener(callback) { receive = callback; } },
    },
    storage: {
      local: { get: async () => ({ desktopExcluded: true, allowedOrigins: [origin] }) },
      managed: { get: async () => state.managed },
    },
    permissions: {
      contains: async ({ origins }) => {
        assert.deepEqual(origins, ["https://editor.example/*"]);
        return state.permitted;
      },
      onRemoved: { addListener() {} },
    },
  };
  t.after(() => { delete globalThis.browser; });
  t.mock.method(globalThis, "fetch", async url => {
    state.loaded++;
    state.onLoad?.();
    return new Response(await readFile(url));
  });
  await import("./dist/chromium/background.mjs?test=" + encodeURIComponent(t.name));
  state.send = (message, from = sender) => new Promise(resolve => {
    assert.equal(receive(message, from, resolve), true);
  });
  return state;
}

test("the background checks the exact sender and current policy before loading the engine", async t => {
  const b = await background(t);
  assert.equal(await b.send(access), true);
  assert.equal(await b.send(access, { ...sender, url: "https://editor.example:5050/" }), false);
  assert.equal(await b.send(access, { ...sender, frameId: 2 }), null);
  b.managed = { redact: ["Email"] };
  assert.equal(await b.send(access), false);
  assert.equal(await b.send(check), null);
  b.managed = {};
  b.permitted = false;
  assert.equal(await b.send(access), false);
  assert.equal(await b.send(check), null);
  assert.equal(b.loaded, 0);
});

test("revoking permission during checker startup discards the pending analysis", async t => {
  const b = await background(t);
  b.onLoad = () => { b.permitted = false; };
  assert.equal(await b.send(check), null);
  assert.equal(b.loaded, 1);
  b.permitted = true;
  const result = await b.send({ ...check, revision: 2 });
  assert.equal(result.revision, 2);
  assert.equal(result.suggestions[0].replacements[0], "were");
  assert.equal(b.loaded, 1);
});
