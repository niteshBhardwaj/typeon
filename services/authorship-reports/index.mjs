import { randomBytes } from "node:crypto";
import { mkdirSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { DatabaseSync } from "node:sqlite";
import { canvasAssignment, validateReport } from "../../apps/word/authorship-report.mjs";
import { wordAccounts } from "../word-accounts.mjs";

const api = "/api/authorship/reports";
const reportId = /^[\w-]{32}$/;
const requestId = /^[0-9a-f-]{36}$/i;
const day = 86_400_000;

function send(response, code, body = null) {
  response.writeHead(code, { "Content-Type": "application/json; charset=utf-8", "Cache-Control": "no-store",
    "Referrer-Policy": "no-referrer", "X-Content-Type-Options": "nosniff" });
  response.end(body === null ? undefined : JSON.stringify(body));
}

async function readJson(request) {
  if (!/^application\/json(?:\s*;|$)/i.test(request.headers["content-type"] ?? "")) return null;
  const chunks = [];
  let length = 0;
  for await (const chunk of request) {
    length += chunk.length;
    if (length > 32_768) return null;
    chunks.push(chunk);
  }
  try { return JSON.parse(Buffer.concat(chunks).toString("utf8")); }
  catch { return null; }
}

export function reportService({ database, accounts, publicOrigin, assignment, allowAuthorship, now = Date.now }) {
  const origin = new URL(publicOrigin);
  if (origin.protocol !== "https:" || origin.origin !== publicOrigin) throw new Error("Use an HTTPS report origin.");
  const { hashes, identity } = wordAccounts(accounts);
  if (!hashes.size) throw new Error("Provision at least one report account.");
  const destination = assignment ? canvasAssignment(assignment) : null;
  if (assignment && !destination) throw new Error("Configure a valid HTTPS Canvas assignment URL.");
  if (database !== ":memory:") {
    database = resolve(database);
    mkdirSync(dirname(database), { recursive: true, mode: 0o700 });
  }
  const db = new DatabaseSync(database);
  db.exec(`CREATE TABLE IF NOT EXISTS reports (
    id TEXT PRIMARY KEY, owner TEXT NOT NULL, recipient TEXT NOT NULL, request TEXT NOT NULL,
    expires INTEGER NOT NULL, payload TEXT, UNIQUE(owner, request)
  )`);
  const find = db.prepare("SELECT * FROM reports WHERE id = ? AND payload IS NOT NULL AND expires > ?");
  const active = db.prepare("SELECT 1 FROM reports WHERE id = ? AND payload IS NOT NULL AND expires > ?");
  const expire = db.prepare("UPDATE reports SET payload = NULL WHERE payload IS NOT NULL AND expires <= ?");
  const list = db.prepare("SELECT id, recipient, expires FROM reports WHERE owner = ? AND payload IS NOT NULL ORDER BY rowid DESC");
  const previous = db.prepare("SELECT * FROM reports WHERE owner = ? AND request = ?");
  const insert = db.prepare("INSERT INTO reports (id, owner, recipient, request, expires, payload) VALUES (?, ?, ?, ?, ?, ?)");
  const revoke = db.prepare("UPDATE reports SET payload = NULL WHERE id = ? AND owner = ? AND payload IS NOT NULL");

  async function handle(request, response, path) {
    if (path === "/api/authorship/config" && request.method === "GET") {
      send(response, 200, { sharing: true, canvasAssignment: destination });
      return true;
    }
    if (path !== api && !path.startsWith(api + "/")) return false;

    const account = identity(request.headers.authorization);
    if (!account) { send(response, 401); return true; }
    if (["POST", "DELETE"].includes(request.method) && request.headers.origin !== publicOrigin) {
      send(response, 403);
      return true;
    }
    expire.run(now());
    const summary = ({ id, recipient, expires }) => ({ id, recipient, expires, url: `${publicOrigin}/reports/${id}` });
    if (path === api && request.method === "GET") {
      send(response, 200, list.all(account).map(summary));
    } else if (path === api && request.method === "POST") {
      if (allowAuthorship) {
        try {
          if (!await allowAuthorship(request.headers.authorization)) { send(response, 403); return true; }
        } catch { send(response, 503); return true; }
      }
      const input = await readJson(request);
      const report = validateReport(input?.report);
      if (!report || !hashes.has(input.recipient) || input.recipient === account ||
          !requestId.test(input.request ?? "") || ![1, 7, 30].includes(input.days)) {
        send(response, 400);
        return true;
      }
      const payload = JSON.stringify(report);
      const earlier = previous.get(account, input.request);
      if (earlier) {
        if (earlier.payload === payload && earlier.recipient === input.recipient && earlier.expires > now())
          send(response, 200, summary(earlier));
        else send(response, 409);
        return true;
      }
      const id = randomBytes(24).toString("base64url");
      const expires = now() + input.days * day;
      insert.run(id, account, input.recipient, input.request, expires, payload);
      send(response, 201, summary({ id, recipient: input.recipient, expires }));
    } else {
      const id = path.startsWith(api + "/") ? path.slice(api.length + 1) : "";
      if (!reportId.test(id)) { send(response, 404); return true; }
      if (request.method === "GET") {
        const row = find.get(id, now());
        if (row && (row.owner === account || row.recipient === account)) send(response, 200, JSON.parse(row.payload));
        else send(response, 404);
      } else if (request.method === "DELETE") {
        send(response, revoke.run(id, account).changes === 1 ? 204 : 404);
      } else send(response, 405);
    }
    return true;
  }

  return { handle, isActive: id => Boolean(active.get(id, now())), close: () => db.close() };
}
