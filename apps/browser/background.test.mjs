import { readFile } from "node:fs/promises";
import { registerHooks } from "node:module";
import assert from "node:assert/strict";
import test from "node:test";
import "./policy.js";

const origin = "https://editor.example:4040";
const sender = { url: origin + "/document", tab: { id: 7 }, frameId: 0 };
const access = { type: "typeon-access", policyKey: TypeOnBrowserPolicy.managedPolicy({}).key };
const check = { ...access, type: "typeon-check", text: "We was ready.", revision: 1 };

async function background(t, source = false) {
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
    if (source) return new Response("Unavailable", { status: 503 });
    return new Response(await readFile(url));
  });
  const entry = new URL(source ? "./background.mjs" : "./dist/chromium/background.mjs", import.meta.url);
  entry.searchParams.set("test", t.name);
  // The extension build copies this single dependency from Word. Source
  // checks resolve it in place, leaving packaged checks on their own files.
  const hooks = source && registerHooks({
    resolve(specifier, context, next) {
      if (context.parentURL === entry.href && specifier === "./checker.mjs")
        return { shortCircuit: true, url: new URL("../word/checker.mjs", import.meta.url).href };
      return next(specifier, context);
    },
  });
  try { await import(entry.href); }
  finally { if (hooks) hooks.deregister(); }
  state.send = (message, from = sender) => new Promise(resolve => {
    assert.equal(receive(message, from, resolve), true);
  });
  return state;
}

for (const source of [true, false]) test((source ? "source" : "packaged") +
    " background checks the exact sender and current policy before loading the engine", async t => {
  const b = await background(t, source);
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

test("an unavailable checker is retried on demand only while the exact origin remains enabled", async t => {
  const b = await background(t, true);
  assert.equal(await b.send(check), null);
  assert.equal(b.loaded, 1);
  b.permitted = false;
  assert.equal(await b.send(check), null);
  assert.equal(b.loaded, 1);
  b.permitted = true;
  assert.equal(await b.send({ ...check, revision: 2 }), null);
  assert.equal(b.loaded, 2);
});

test("revoking permission during packaged checker startup discards the pending analysis", async t => {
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
