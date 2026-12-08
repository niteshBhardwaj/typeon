import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { createServer } from "node:http";
import test from "node:test";
import { aiTextService } from "./index.mjs";

test("enforces individual, organization, restricted and unprovisioned access for both Word endpoints", async () => {
  const ids = ["individual", "work", "restricted", "unassigned"];
  const key = id => id.padEnd(43, "_");
  const hash = id => createHash("sha256").update(key(id)).digest("hex");
  const origin = "https://localhost:43111";
  let modelCalls = 0;
  const service = aiTextService({ accounts: Object.fromEntries(ids.map(id => [id, hash(id)])),
    tiers: { individual: "individual", work: "organization", restricted: "restricted" }, origin,
    model: { isEnglish: () => true, async score() { modelCalls++; return 0.60; } },
  });
  const server = createServer(async (request, response) => {
    if (!await service.handle(request, response, request.url)) response.writeHead(404).end();
  });
  await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
  const request = (route, account, paragraphs, from = origin) => {
    const headers = { Origin: from, "Content-Type": "application/json" };
    if (account) headers.Authorization = "Bearer " + account + "." + key(account);
    return fetch("http://127.0.0.1:" + server.address().port + "/api/ai-text/" + route,
      { method: paragraphs ? "POST" : "GET", headers, body: paragraphs && JSON.stringify({ paragraphs }) });
  };
  try {
    const text = [Array(100).fill("word").join(" ")];
    assert.equal((await request("config")).status, 200);
    for (const [account, status] of [[null, 401], ["unknown", 401], ["restricted", 403], ["unassigned", 403]]) {
      assert.equal((await request("access", account)).status, status);
      assert.equal((await request("estimate", account, text)).status, status);
    }
    assert.equal((await request("estimate", "individual", text, "https://another.example")).status, 403);
    assert.equal((await request("estimate", "individual", [42])).status, 400);
    assert.equal(modelCalls, 0);
    for (const [account, tier] of [["individual", "individual"], ["work", "organization"]]) {
      assert.deepEqual(await (await request("access", account)).json(), { tier });
      const response = await request("estimate", account, text);
      assert.equal(response.status, 200);
      assert.equal(response.headers.get("cache-control"), "no-store");
      const result = await response.json();
      assert.equal(result.tier, tier);
      assert.equal(result.label, "uncertain");
      assert.equal(result.assessedWords, 100);
      assert.equal(JSON.stringify(result).includes("word word"), false);
    }
    assert.equal(modelCalls, 2);
  } finally {
    await new Promise(resolve => server.close(resolve));
  }
});
