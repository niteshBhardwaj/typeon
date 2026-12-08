import { wordAccounts } from "../word-accounts.mjs";
import { estimateText, validParagraphs } from "./estimate.mjs";

const api = "/api/ai-text/";
const maximumBytes = 200 * 1024;

function send(response, code, payload) {
  if (response.destroyed) return;
  response.writeHead(code, { "Content-Type": "application/json; charset=utf-8", "Cache-Control": "no-store",
    "Referrer-Policy": "no-referrer", "X-Content-Type-Options": "nosniff" });
  response.end(payload === undefined ? undefined : JSON.stringify(payload));
}

async function readParagraphs(request) {
  if (!/^application\/json(?:\s*;|$)/i.test(request.headers["content-type"] ?? "") ||
      Number(request.headers["content-length"]) > maximumBytes) return null;
  const chunks = [];
  let length = 0;
  for await (const chunk of request.iterator({ destroyOnReturn: false })) {
    length += chunk.length;
    if (length > maximumBytes) return null;
    chunks.push(chunk);
  }
  try {
    const input = JSON.parse(Buffer.concat(chunks).toString("utf8"));
    return validParagraphs(input?.paragraphs) ? input.paragraphs : null;
  } catch { return null; }
}

export function aiTextService({ accounts, tiers, model, origin }) {
  const { hashes, identity } = wordAccounts(accounts);
  const rules = new Map(Object.entries(tiers));
  for (const [account, tier] of rules) {
    if (!hashes.has(account) || !["individual", "organization", "restricted"].includes(tier))
      throw new Error("Invalid Word AI-text tier configuration.");
  }
  let busy = false;

  async function handle(request, response, path) {
    if (path === api + "config" && request.method === "GET") {
      send(response, 200, { available: true });
      return true;
    }
    const check = path === api + "access" && request.method === "GET";
    const estimate = path === api + "estimate" && request.method === "POST";
    if (!check && !estimate) return false;

    const account = identity(request.headers.authorization);
    const tier = rules.get(account);
    if (!account) send(response, 401);
    else if (!["individual", "organization"].includes(tier)) send(response, 403, { code: "tier" });
    else if (check) send(response, 200, { tier });
    else if (request.headers.origin !== origin) send(response, 403);
    else if (busy) send(response, 429);
    else {
      busy = true;
      try {
        const paragraphs = await readParagraphs(request);
        if (!paragraphs) send(response, 400);
        else {
          const result = await estimateText(paragraphs, model, () => response.destroyed);
          if (result) send(response, 200, { tier, ...result });
        }
      } catch {
        send(response, 503);
      } finally {
        busy = false;
      }
    }
    return true;
  }

  return { handle, close: () => model.close() };
}
