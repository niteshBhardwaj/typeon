import assert from "node:assert/strict";
import { once } from "node:events";
import { readFile } from "node:fs/promises";
import { createServer } from "node:http";
import test from "node:test";
import { checkAiText } from "./ai-text-pane.mjs";
import { deploymentSensitivity, DocumentSensitivity, SensitivityDenied, validateSensitivityPolicy } from "./sensitivity.mjs";
import { WordAdapter } from "./word-adapter.mjs";

const policy = JSON.parse(await readFile(new URL("../../fixtures/word-sensitivity/task-43.json", import.meta.url)));
const [allowed] = policy.allowed;
const [restricted] = policy.restricted;
const publicText = "TASK-43 synthetic public draft";
const protectedText = "TASK-43 synthetic protected draft";

function fixture(initial) {
  let label = initial;
  let changed;
  const gate = new DocumentSensitivity(policy, { read: () => label, onChanged: listener => { changed = listener; } });
  return { gate, change(next) { label = next; changed(); } };
}

test("unlabeled, unknown, restricted, and another tenant's label stop before host reads and dispatch", async () => {
  for (const [label, state] of [
    [null, "unlabeled"], [undefined, "unknown"], [restricted, "restricted"],
    [{ ...allowed, siteId: "10000000-0000-4000-8000-000000000099" }, "unknown"],
    [{ name: "Public", id: allowed.id }, "unknown"],
  ]) {
    const { gate } = fixture(label);
    const unexpected = () => assert.fail("Blocked document reached a read or request");
    await assert.rejects(checkAiText("fixture", new AbortController().signal, unexpected, unexpected, unexpected, gate),
      SensitivityDenied);
    assert.equal(gate.state, state);
    const adapter = new WordAdapter({ run: unexpected }, true, true, null, gate);
    assert.equal(await adapter.capture(() => true), null);
    assert.equal(await adapter.captureBodySnapshot(() => true), null);
    assert.equal(await adapter.edit({}, () => true), "stale");
  }
});

test("the deployed guard stays closed without a document-bound reader and change subscription", async () => {
  const config = Buffer.from(JSON.stringify(policy)).toString("base64");
  const gate = deploymentSensitivity({ querySelector: () => ({ content: config }) });
  await assert.rejects(gate.begin(), SensitivityDenied);
  assert.equal(gate.state, "unknown");
  const readOnly = new DocumentSensitivity(policy, { read: () => assert.fail("unsupported reader") });
  await assert.rejects(readOnly.begin(), SensitivityDenied);
  assert.throws(() => validateSensitivityPolicy({ ...policy, restricted: [allowed] }), /Invalid/);
  const invalid = deploymentSensitivity({ querySelector: () => ({ content: "invalid" }) });
  await assert.rejects(invalid.begin(), SensitivityDenied);
  assert.equal(deploymentSensitivity({ querySelector: () => null }), null);
});

test("a label read that finishes after revocation cannot authorize an old snapshot", async () => {
  let changed;
  let resolveRead;
  const old = new Promise(resolve => { resolveRead = resolve; });
  let reading = old;
  const gate = new DocumentSensitivity(policy, { read: () => reading, onChanged: listener => { changed = listener; } });
  const pending = gate.begin();
  reading = restricted;
  changed();
  resolveRead(allowed);
  await assert.rejects(pending, SensitivityDenied);
  assert.equal(gate.state, "restricted");
});

test("revocation during an isolated estimate suppresses the old result even if access returns", async () => {
  for (const phase of ["capture", "dispatch", "reply"]) {
    const { gate, change } = fixture(allowed);
    const requests = [];
    function interrupt(at) {
      if (at === phase) {
        change(restricted);
        change(allowed);
      }
    }
    const estimate = checkAiText("fixture", new AbortController().signal, current => {
      interrupt("capture");
      return current() ? { paragraphs: [{ text: publicText }] } : null;
    }, progress => {
      if (progress.startsWith("Estimating")) interrupt("dispatch");
    }, async (method, _, credential, signal) => {
      requests.push(method);
      if (method === "POST") {
        interrupt("reply");
        assert.ok(signal.aborted);
      }
      return { label: "weaker" };
    }, gate);
    await assert.rejects(estimate, SensitivityDenied);
    assert.deepEqual(requests, phase === "reply" ? ["GET", "POST"] : ["GET"]);
    assert.ok(gate.current(await gate.begin()));
  }
});

async function wire(t, holdPost = false) {
  const requests = [];
  const arrived = Promise.withResolvers();
  const interrupted = Promise.withResolvers();
  const server = createServer(async (incoming, response) => {
    if (incoming.method === "POST") {
      response.on("close", () => { if (!response.writableEnded) interrupted.resolve(); });
      const chunks = [];
      for await (const chunk of incoming) chunks.push(chunk);
      requests.push({ method: "POST", body: Buffer.concat(chunks).toString() });
      arrived.resolve();
      if (holdPost) return;
    } else requests.push({ method: incoming.method });
    response.writeHead(200, { "Content-Type": "application/json" }).end('{"label":"weaker"}');
  });
  server.listen(0, "127.0.0.1");
  await once(server, "listening");
  t.after(() => {
    server.closeAllConnections();
    return new Promise(resolve => server.close(resolve));
  });
  const origin = `http://127.0.0.1:${server.address().port}`;
  return { requests, arrived: arrived.promise, interrupted: interrupted.promise,
    request: async (method, path, _, signal, paragraphs) => {
      const response = await fetch(origin + "/" + path, { method, signal, body: paragraphs ? JSON.stringify({ paragraphs }) : undefined });
      return response.json();
    } };
}

test("only allowed text passes through the real HTTP boundary before a label change", { timeout: 5000 }, async t => {
  const transport = await wire(t);
  const { gate, change } = fixture({ id: allowed.id.toUpperCase(), siteId: allowed.siteId });
  const run = text => checkAiText("fixture", new AbortController().signal, () => ({ paragraphs: [{ text }] }),
    () => {}, transport.request, gate);
  assert.equal((await run(publicText)).result.label, "weaker");
  change(restricted);
  await assert.rejects(run(protectedText), SensitivityDenied);
  assert.deepEqual(transport.requests, [{ method: "GET" },
    { method: "POST", body: JSON.stringify({ paragraphs: [publicText] }) }]);
  assert.doesNotMatch(JSON.stringify(transport.requests), /protected draft/);
});

test("a label change during capture stops the provider read and never posts text", { timeout: 5000 }, async t => {
  const transport = await wire(t);
  const { gate, change } = fixture(allowed);
  const started = Promise.withResolvers();
  const release = Promise.withResolvers();
  let providerReads = 0;
  const pending = checkAiText("fixture", new AbortController().signal, async current => {
    started.resolve();
    await release.promise;
    if (!current()) return null;
    providerReads++;
    return { paragraphs: [{ text: protectedText }] };
  }, () => {}, transport.request, gate);
  const denied = assert.rejects(pending, SensitivityDenied);
  await started.promise;
  change(restricted);
  release.resolve();
  await denied;
  assert.equal(providerReads, 0);
  assert.deepEqual(transport.requests, [{ method: "GET" }]);
});

test("a change after capture and before dispatch prevents a POST", { timeout: 5000 }, async t => {
  const transport = await wire(t);
  const { gate, change } = fixture(allowed);
  await assert.rejects(checkAiText("fixture", new AbortController().signal, () => ({ paragraphs: [{ text: publicText }] }),
    phase => { if (phase.startsWith("Estimating")) change(restricted); }, transport.request, gate), SensitivityDenied);
  assert.deepEqual(transport.requests, [{ method: "GET" }]);
});

test("revoking a pending POST aborts the HTTP response and a fresh allowed label cannot revive it", { timeout: 5000 }, async t => {
  const transport = await wire(t, true);
  const { gate, change } = fixture(allowed);
  const pending = checkAiText("fixture", new AbortController().signal, () => ({ paragraphs: [{ text: publicText }] }),
    () => {}, transport.request, gate);
  const denied = assert.rejects(pending, SensitivityDenied);
  await transport.arrived;
  change(restricted);
  await denied;
  await transport.interrupted;
  assert.deepEqual(transport.requests, [{ method: "GET" },
    { method: "POST", body: JSON.stringify({ paragraphs: [publicText] }) }]);
  change(allowed);
  await assert.rejects(checkAiText("fixture", new AbortController().signal, () => ({ paragraphs: [{ text: publicText }] }),
    () => {}, async (_verb, route) => {
      if (route === "estimate") {
        change(restricted);
        change(allowed);
      }
      return { label: "weaker" };
    }, gate), SensitivityDenied);
});
