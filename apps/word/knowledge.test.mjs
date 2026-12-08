import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { createServer } from "node:http";
import test from "node:test";
import { guideProxy } from "./guide-proxy.mjs";
import { catalogStillCurrent, findKnowledge } from "./knowledge-pane.mjs";

const fixture = JSON.parse(await readFile(new URL("../../fixtures/knowledge/task-40-terms.json", import.meta.url), "utf8"));

test("Knowledge Share finds whole aliases, skips ambiguity and tracked deletions, and preserves case-sensitive names", () => {
  const match = paragraphs => findKnowledge(fixture, paragraphs).map(({ id, label }) => [id, label]);
  const outside = "Relay Board inside the removed section.";
  assert.deepEqual(match([{ text: outside, deleted: { start: 0, end: outside.length } },
    { text: "Mention xRB and cad, then CAD. The RB meets at the launch desk." }]),
  [["cad", "CAD"], ["relay-board", "RB"]]);
  assert.deepEqual(match([{ text: "xRB; relay boardwalk; launch desk; cad." }]), []);
  assert.deepEqual(match([{ text: "Next, consult the HANDOFF BOARD." }]), [["relay-board", "HANDOFF BOARD"]]);
});

test("an open definition cannot outlive a changed catalog, different group, or expired term", () => {
  const catalog = { organization: "northwind", group: "editing", version: 1, terms: fixture };
  const matches = findKnowledge(fixture, [{ text: "Check the relay board." }]);
  assert.equal(catalogStillCurrent(catalog, { ...catalog }, matches), true);
  assert.equal(catalogStillCurrent(catalog, { ...catalog, version: 2 }, matches), false);
  assert.equal(catalogStillCurrent(catalog, { ...catalog, organization: "harbour" }, matches), false);
  assert.equal(catalogStillCurrent(catalog, { ...catalog, group: "finance" }, matches), false);
  assert.equal(catalogStillCurrent(catalog, { ...catalog, terms: fixture.slice(1) }, matches), false);
});

test("the Word Knowledge Share proxy forwards only account-scoped catalog reads and never a draft", async () => {
  const observed = [];
  const key = "k".repeat(43);
  const upstream = createServer(async (request, response) => {
    let size = 0;
    for await (const part of request) size += part.length;
    observed.push([request.method, request.url, request.headers.authorization === "Bearer " + key, size]);
    response.writeHead(200, { "Content-Type": "application/json" }).end(JSON.stringify({ terms: fixture }));
  });
  const proxy = createServer(async (request, response) => {
    if (!await handle(request, response, request.url.split("?")[0])) response.writeHead(404).end();
  });
  async function listen(server) {
    await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
    return "http://127.0.0.1:" + server.address().port;
  }
  const handle = guideProxy(await listen(upstream), "knowledge");
  try {
    const origin = await listen(proxy);
    const headers = { Authorization: "Bearer " + key };
    assert.equal((await fetch(origin + "/api/knowledge/config")).status, 200);
    assert.equal((await fetch(origin + "/api/knowledge/accounts/reader")).status, 401);
    assert.equal((await fetch(origin + "/api/knowledge/accounts/reader/admin", { headers })).status, 401);
    assert.equal((await fetch(origin + "/api/knowledge/accounts/reader", { headers, method: "POST" })).status, 404);
    const allowed = await fetch(origin + "/api/knowledge/accounts/reader?context=ignored", { headers });
    assert.equal(allowed.headers.get("cache-control"), "no-store");
    assert.equal((await allowed.json()).terms.length, fixture.length);
    assert.deepEqual(observed, [["GET", "/v1/knowledge/reader", true, 0]]);
  } finally {
    await Promise.all([proxy, upstream].map(server => new Promise(resolve => server.close(resolve))));
  }
});
