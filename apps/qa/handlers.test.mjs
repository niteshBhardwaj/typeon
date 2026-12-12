// Call handlers directly with local streams. No HTTP server or account is used.
import assert from "node:assert/strict";
import { createHash, randomUUID } from "node:crypto";
import { Readable } from "node:stream";
import test from "node:test";
import { aiTextService } from "../../services/ai-text/index.mjs";
import { reportService } from "../../services/authorship-reports/index.mjs";
import { createReport } from "../word/authorship-report.mjs";
import { guideProxy } from "../word/guide-proxy.mjs";

const origin = "https://offline.example.test";
const key = "x".repeat(43);
const digest = createHash("sha256").update(key).digest("hex");
const accounts = { writer: digest, reader: digest, other: digest };

async function invoke(handle, path, { method = "GET", account = "writer", body, headers } = {}) {
  const bytes = Buffer.from(JSON.stringify(body) ?? "");
  const request = Readable.from([bytes.subarray(0, 8), bytes.subarray(8)]);
  request.method = method;
  request.headers = { origin, "content-type": "application/json", authorization: "Bearer " + account + "." + key, ...headers };
  const response = {
    writeHead(status, headers) { this.status = status; this.headers = new Headers(headers); return this; },
    end(value) { this.body = value && JSON.parse(value.toString()); },
  };
  assert.equal(await handle(request, response, path), true);
  assert.equal(response.headers.get("cache-control"), "no-store");
  return response;
}

test("guide and knowledge handlers forward only the requested catalog and bound the response", async t => {
  const calls = [];
  let reply;
  t.mock.method(globalThis, "fetch", async (url, options) => {
    calls.push([url.href, options.redirect, options.body, options.headers.Authorization]);
    return reply;
  });
  for (const resource of ["style-guides", "knowledge"]) {
    const proxy = guideProxy(origin, resource);
    const route = "/api/" + resource + "/accounts/writer";
    const read = () => invoke(proxy, route, { headers: { authorization: "Bearer " + key } });
    assert.equal((await invoke(proxy, route)).status, 401);
    reply = Response.json({ version: 1 });
    assert.deepEqual((await read()).body, { version: 1 });
    reply = new Response("x".repeat(256 * 1024 + 1));
    assert.equal((await read()).status, 503);
    reply = new Response(null, { status: 403 });
    assert.equal((await read()).status, 403);
    assert.deepEqual(calls.splice(0), Array(3).fill([origin + "/v1/" + resource + "/writer", "error", undefined, "Bearer " + key]));
  }
});

test("AI text handling gates dispatch, rejects concurrent estimates and recovers after model failure", async () => {
  const started = Promise.withResolvers();
  const pending = Promise.withResolvers();
  let calls = 0;
  const model = { isEnglish: () => true, async score() {
    if (++calls === 1) { started.resolve(); return pending.promise; }
    return 0.15;
  } };
  const { handle } = aiTextService({ accounts, origin, tiers: { writer: "individual", reader: "restricted" }, model });
  const check = options => invoke(handle, "/api/ai-text/estimate", { method: "POST",
    body: { paragraphs: ["word ".repeat(100)] }, ...options });
  assert.equal((await check({ account: "reader" })).status, 403);
  assert.equal((await check({ headers: { origin: "https://other.example.test" } })).status, 403);
  assert.equal((await check({ body: { paragraphs: ["x".repeat(4097)] } })).status, 400);
  assert.equal(calls, 0);
  const first = check();
  await started.promise;
  assert.equal((await check()).status, 429);
  pending.reject(new Error("Model stopped"));
  assert.equal((await first).status, 503);
  assert.equal((await check()).body.label, "weaker");
  assert.equal(calls, 2);
});

test("in-memory report sharing honors permission, retry identity, revocation, expiry and recipient scope", async t => {
  let now = 1_000_000, allowed = false;
  const service = reportService({ accounts, publicOrigin: origin, database: ":memory:", now: () => now,
    allowAuthorship: () => allowed });
  t.after(() => service.close());
  const report = createReport({ entries: [{ kind: "proofreading", at: "2026-12-12T12:30:00Z",
    text: "private draft" }] }, 25, true);
  const api = "/api/authorship/reports";
  const post = request => invoke(service.handle, api, { method: "POST", body: { report, days: 1, request, recipient: "reader" } });
  const id = randomUUID();
  assert.equal((await post(id)).status, 403);
  allowed = true;
  const first = await post(id);
  assert.equal(first.status, 201);
  assert.deepEqual((await post(id)).body, first.body);
  const read = (record, account, method = "GET") => invoke(service.handle, api + "/" + record.id, { account, method });
  const shared = await read(first.body, "reader");
  assert.deepEqual(shared.body, report);
  assert.doesNotMatch(JSON.stringify(shared.body), /private draft/);
  assert.equal((await read(first.body, "other")).status, 404);
  assert.equal((await read(first.body, "reader", "DELETE")).status, 404);
  assert.equal((await read(first.body, "writer", "DELETE")).status, 204);
  assert.equal((await read(first.body, "reader")).status, 404);
  assert.equal((await post(id)).status, 409);
  const second = await post(randomUUID());
  now = second.body.expires;
  assert.equal((await read(second.body, "reader")).status, 404);
  assert.deepEqual((await invoke(service.handle, api)).body, []);
});
