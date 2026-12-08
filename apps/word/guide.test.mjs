import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { createServer } from "node:http";
import test from "node:test";
import { openChecker } from "./checker.mjs";
import { brandDescription, sameGuide } from "./guide-pane.mjs";
import { guideProxy } from "./guide-proxy.mjs";
import { ReviewSession } from "./review.mjs";

const fixture = JSON.parse(await readFile(new URL("../../fixtures/style-guides/task-39.json", import.meta.url), "utf8"));

test("Word review on the real WebAssembly checker refreshes both the rule and the brand feedback", async () => {
  const wasm = await readFile(new URL("./dist/writing_engine.wasm", import.meta.url));
  const analyze = await openChecker(wasm);
  const paragraph = { id: "0", text: fixture.draft, paragraph: {} };
  const adapter = {
    capture: async () => ({ mode: "cursor", paragraphs: [paragraph] }),
    release: async () => {},
    annotate: async () => "unavailable",
  };
  const session = new ReviewSession(adapter, analyze, "guide-fixture");
  const guide = (organization, version, pack) => ({ organization, group: "editing", version, pack });
  const northwind = guide("northwind", 1, fixture.alpha);
  const harbour = guide("harbour", 1, fixture.beta);
  const rollout = guide("northwind", 2, fixture.alphaNext);
  const restored = guide("northwind", 3, fixture.alpha);
  const seen = [];
  for (const pack of [northwind, harbour, rollout, restored]) {
    const scope = await session.refresh("cursor", pack);
    const replacements = scope.items.filter(item => item.source === "organization").map(item => item.replacements[0]);
    const feedback = scope.brandTones[0].feedback;
    seen.push([replacements, feedback.outcome, brandDescription(feedback)]);
  }
  assert.deepEqual(seen.map(([terms, tone]) => [terms, tone]), [
    [["colour", "welcome kit"], "aligned"],
    [["starter pack"], "discouraged"],
    [["welcome folder"], "aligned"],
    [["colour", "welcome kit"], "aligned"],
  ]);
  assert.match(seen[0][2], /match/);
  assert.match(seen[1][2], /discouraged/);
  assert.equal(sameGuide(northwind, harbour), false);
  assert.equal(sameGuide(rollout, restored), false);
  assert.equal(sameGuide(restored, { ...restored }), true);
  const local = await session.refresh();
  assert.equal(local.items.some(item => item.source === "organization"), false);
  assert.deepEqual(local.brandTones, []);
});

test("Word rejects a result from an earlier or unrelated guide revision", async () => {
  const requested = { organization: "northwind", group: "editing", version: 3 };
  const adapter = { capture: async () => ({ mode: "cursor", paragraphs: [{ id: "0", text: "Sample." }] }), release: async () => {} };
  const session = new ReviewSession(adapter,
    async request => ({ ...request, suggestions: [], guide: { ...requested, version: 2 } }), "stale");
  await assert.rejects(session.refresh("cursor", requested), /Word snapshot/);
});

test("Word proxy forwards only bounded guide reads and credentials to its configured origin", async () => {
  const observed = [];
  const key = "k".repeat(43);
  const upstream = createServer((request, response) => {
    observed.push([request.method, request.url, request.headers.authorization === "Bearer " + key]);
    response.writeHead(request.url.endsWith("/alpha") ? 200 : 401, { "Content-Type": "application/json" })
      .end(JSON.stringify({ account: "alpha" }));
  });
  const proxy = createServer(async (request, response) => {
    if (!await handle(request, response, request.url)) response.writeHead(404).end();
  });
  const origin = async server => {
    await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
    return "http://127.0.0.1:" + server.address().port;
  };
  const handle = guideProxy(await origin(upstream));
  try {
    const base = await origin(proxy) + "/api/style-guides/";
    const request = (path, init) => fetch(base + path, init);
    const headers = { Authorization: "Bearer " + key };
    assert.equal((await request("config")).status, 200);
    assert.equal((await request("accounts/alpha")).status, 401);
    assert.equal((await request("accounts/alpha", { method: "POST", headers })).status, 404);
    const permitted = await request("accounts/alpha", { headers });
    assert.equal(permitted.headers.get("cache-control"), "no-store");
    assert.deepEqual(await permitted.json(), { account: "alpha" });
    assert.equal((await request("accounts/beta", { headers })).status, 401);
    assert.deepEqual(observed, [["GET", "/v1/style-guides/alpha", true], ["GET", "/v1/style-guides/beta", true]]);
  } finally {
    await Promise.all([upstream, proxy].map(server => new Promise(resolve => server.close(resolve))));
  }
});
