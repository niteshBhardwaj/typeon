import assert from "node:assert/strict";
import { createHash, randomBytes, randomUUID } from "node:crypto";
import { once } from "node:events";
import { mkdtemp, rm } from "node:fs/promises";
import { createServer } from "node:http";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { test } from "node:test";
import { canvasAssignment, createReport, reportLabels, validateReport } from "../../apps/word/authorship-report.mjs";
import { reportService } from "./index.mjs";

const publicOrigin = "https://reports.example.test";
const assignment = "https://canvas.example.test/courses/21/assignments/42";
const api = "/api/authorship/reports";
const history = {
  phase: "stopped",
  entries: ["preexisting", "unknown", "pause", "resume", "proofreading", "generative", "stop"].map((kind, index) => ({
    kind, at: `2026-11-27T13:1${index}:00.000Z`, text: "private draft", session: "private session",
    operation: "private operation", ranges: [{ paragraph: "private paragraph", start: 0, end: 4 }],
  })),
};

test("a scoped summary and optional metadata replay omit draft data and show known gaps", () => {
  const replay = createReport(history, 25, true);
  assert.equal(replay.count, 7);
  assert.deepEqual(replay.counts, { proofreading: 1, generative: 1, unknown: 1 });
  assert.equal(replay.hasGaps, true);
  assert.deepEqual(replay.replay.map(event => event.kind), history.entries.map(event => event.kind));
  assert.match(reportLabels.preexisting, /origin unknown/);
  assert.match(reportLabels.pause, /paused.*origin unknown/);
  assert.equal(reportLabels.resume, "Tracking resumed");
  assert.doesNotMatch(JSON.stringify(replay), /private|paragraph|ranges|session|operation/);
  assert.deepEqual(validateReport(replay), replay);
  assert.equal(validateReport({ ...replay, hasGaps: false }), null);
  assert.equal(validateReport({ ...replay, counts: { ...replay.counts, unknown: 2 } }), null);
  assert.equal(validateReport({ ...replay, replay: [ ...replay.replay.slice(0, -1), { kind: "stop", at: "invalid date" } ] }), null);

  const recent = createReport(history, 2, false);
  assert.deepEqual(recent, { version: 1, count: 2, counts: { proofreading: 0, generative: 1, unknown: 0 },
    hasGaps: false, truncated: true, replay: null });
  assert.equal(createReport({ ...history, interrupted: true }, 2, false).hasGaps, true);
  assert.equal(createReport({ ...history, phase: "paused" }, 2, false).hasGaps, true);
});

test("Canvas handoff accepts only the configured HTTPS assignment and strips extra parameters", () => {
  assert.equal(canvasAssignment(assignment + "/?access_token=fixture#fragment"), assignment);
  for (const invalid of [undefined, "//canvas.example.test/courses/21/assignments/42", assignment.replace("https:", "http:"),
    assignment.replace("canvas.", "user:pass@canvas."), assignment.replace("/assignments/42", "/files/42"),
    assignment + "/submissions", "javascript:alert(1)"]) assert.equal(canvasAssignment(invalid), null);
});

async function listen(handler) {
  const server = createServer(handler);
  server.listen(0, "127.0.0.1");
  await once(server, "listening");
  return { url: `http://127.0.0.1:${server.address().port}`, close: () => new Promise(resolve => server.close(resolve)) };
}

test("direct report publishing requires current managed Authorship permission", async t => {
  const key = "k".repeat(43);
  const authorization = "Bearer author." + key;
  const accounts = Object.fromEntries(["author", "recipient"].map(id =>
    [id, createHash("sha256").update(key).digest("hex")]));
  let permission = false;
  const service = reportService({ database: ":memory:", accounts, publicOrigin, allowAuthorship: value => {
    assert.equal(value, authorization);
    return permission;
  } });
  const server = await listen((request, response) => service.handle(request, response, request.url));
  t.after(async () => { await server.close(); service.close(); });
  const body = { recipient: "recipient", request: randomUUID(), days: 7, report: createReport(history, 25, true) };
  const post = () => fetch(server.url + api, { method: "POST", headers: { Authorization: authorization,
    Origin: publicOrigin, "Content-Type": "application/json" }, body: JSON.stringify(body) });
  assert.equal((await post()).status, 403);
  permission = true;
  assert.equal((await post()).status, 201);
  permission = false;
  assert.equal((await post()).status, 403);
});

// Isolated contract fixture for a Canvas Website URL submission. Each role uses its own credential.
async function canvasFixture(expectedReportUrl) {
  const student = randomBytes(32).toString("base64url");
  const instructor = randomBytes(32).toString("base64url");
  const submissions = "/api/v1/courses/21/assignments/42/submissions";
  let submitted;
  const server = await listen(async (request, response) => {
    if (request.url !== submissions) return response.writeHead(404).end();
    if (request.method === "POST" && request.headers.authorization === `Bearer ${student}`) {
      const chunks = [];
      for await (const chunk of request) chunks.push(chunk);
      const form = new URLSearchParams(Buffer.concat(chunks).toString("utf8"));
      if (form.get("submission[submission_type]") !== "online_url" || form.get("submission[url]") !== expectedReportUrl ||
          [...form.keys()].length !== 2) return response.writeHead(400).end();
      submitted = { url: form.get("submission[url]"), submission_type: "online_url" };
      return response.writeHead(201, { "Content-Type": "application/json" }).end(JSON.stringify(submitted));
    }
    if (request.method === "GET" && request.headers.authorization === `Bearer ${instructor}` && submitted)
      return response.writeHead(200, { "Content-Type": "application/json" }).end(JSON.stringify([submitted]));
    response.writeHead(403).end();
  });
  return { ...server, submissions, student, instructor };
}

test("isolated Canvas handoff and separate report accounts enforce scope, revocation and expiry across restart", async t => {
  const directory = await mkdtemp(join(tmpdir(), "typeon-reports-"));
  const keys = Object.fromEntries(["author", "recipient", "other"].map(id => [id, randomBytes(36).toString("base64url")]));
  const accounts = Object.fromEntries(Object.entries(keys).map(([id, key]) => [id, createHash("sha256").update(key).digest("hex")]));
  let now = Date.parse("2026-11-27T13:00:00Z");
  const options = { database: join(directory, "reports.sqlite"), accounts, publicOrigin, assignment, now: () => now };
  let service;
  let endpoint;
  async function start() {
    service = reportService(options);
    endpoint = await listen((request, response) => service.handle(request, response, request.url).then(handled => {
      if (!handled) response.writeHead(404).end();
    }).catch(() => response.writeHead(500).end()));
  }
  async function stop() {
    await endpoint?.close();
    service?.close();
    service = endpoint = undefined;
  }
  t.after(async () => {
    await stop();
    await rm(directory, { recursive: true });
  });
  await start();

  const request = (path, id, { method = "GET", body, origin = publicOrigin, key = keys[id] } = {}) =>
    fetch(endpoint.url + path, { method, headers: { Origin: origin, ...(id && { Authorization: `Bearer ${id}.${key}` }),
      ...(body && { "Content-Type": "application/json" }) }, body: body && JSON.stringify(body) });

  const config = await (await request("/api/authorship/config")).json();
  assert.deepEqual(config, { sharing: true, canvasAssignment: assignment });
  const approved = createReport(history, 25, true);
  const input = { recipient: "recipient", days: 7, request: randomUUID(), report: {
    ...approved, documentUrl: "https://private.example.test", author: "private name", clipboard: "private paste",
    replay: approved.replay.map(event => ({ ...event, text: "private draft", operation: "private operation", ranges: [] })),
  } };
  assert.equal((await request(api, "author", { method: "POST", body: input, origin: "https://wrong.example.test" })).status, 403);
  assert.equal((await request(api, "author", { method: "POST", body: { ...input, recipient: "unknown" } })).status, 400);
  const created = await request(api, "author", { method: "POST", body: input });
  assert.equal(created.status, 201);
  const first = await created.json();
  assert.match(first.url, /^https:\/\/reports\.example\.test\/reports\/[\w-]{32}$/);
  assert.equal(service.isActive(first.id), true);
  const path = `${api}/${first.id}`;
  assert.equal((await request(api, "author", { method: "POST", body: input })).status, 200);
  assert.equal((await request(path)).status, 401);
  assert.equal((await request(path, "recipient", { key: keys.other })).status, 401);
  assert.equal((await request(path, "other")).status, 404);
  assert.equal((await request(path, "recipient", { method: "DELETE" })).status, 404);
  assert.deepEqual(await (await request(api, "recipient")).json(), []);
  assert.deepEqual(await (await request(api, "author")).json(), [first]);

  const privateShare = await (await request(api, "author", { method: "POST", body: {
    recipient: "other", days: 1, request: randomUUID(), report: createReport(history, 2, false),
  } })).json();
  const privatePath = `${api}/${privateShare.id}`;
  assert.equal((await request(privatePath, "recipient")).status, 404);
  assert.equal((await (await request(privatePath, "other")).json()).replay, null);

  const canvas = await canvasFixture(first.url);
  t.after(() => canvas.close());
  const destination = new URL(config.canvasAssignment);
  const canvasApi = destination.pathname.replace(/\/$/, "") + "/submissions";
  assert.equal("/api/v1" + canvasApi, canvas.submissions);
  const submit = await fetch(canvas.url + canvas.submissions, { method: "POST", headers: { Authorization: `Bearer ${canvas.student}` },
    body: new URLSearchParams({ "submission[submission_type]": "online_url", "submission[url]": first.url }) });
  assert.equal(submit.status, 201);
  assert.equal((await fetch(canvas.url + canvas.submissions, { headers: { Authorization: `Bearer ${canvas.student}` } })).status, 403);
  const [submitted] = await (await fetch(canvas.url + canvas.submissions, { headers: { Authorization: `Bearer ${canvas.instructor}` } })).json();
  assert.deepEqual(submitted, { url: first.url, submission_type: "online_url" });
  const recipientPath = api + new URL(submitted.url).pathname.replace("/reports", "");
  const reader = await request(recipientPath, "recipient");
  assert.equal(reader.headers.get("cache-control"), "no-store");
  assert.equal(reader.headers.get("referrer-policy"), "no-referrer");
  assert.deepEqual(await reader.json(), approved);
  assert.equal((await request(path, "author", { method: "DELETE" })).status, 204);
  assert.equal(service.isActive(first.id), false);
  assert.equal((await request(recipientPath, "recipient")).status, 404);
  assert.equal((await request(path, "author")).status, 404);
  assert.equal((await request(api, "author", { method: "POST", body: input })).status, 409);

  await stop();
  await start();
  assert.equal(service.isActive(first.id), false);
  assert.equal((await request(recipientPath, "recipient")).status, 404);
  assert.deepEqual(await (await request(api, "author")).json(), [privateShare]);
  now += 86_400_000;
  assert.equal(service.isActive(privateShare.id), false);
  assert.equal((await request(privatePath, "other")).status, 404);
  assert.deepEqual(await (await request(api, "author")).json(), []);
});
