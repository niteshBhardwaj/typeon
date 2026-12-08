import { createServer } from "node:https";
import { readFile } from "node:fs/promises";
import { guideProxy } from "./guide-proxy.mjs";
import { managedAuthorshipLookup } from "./managed-authorship-proxy.mjs";
import { sensitivityMetadata } from "./sensitivity.mjs";

const [cert, key] = process.argv.slice(2);
if (!cert || !key) throw new Error("Pass the localhost certificate and private key paths.");
const environmentEntries = prefix => Object.fromEntries(Object.entries(process.env).filter(([name]) => name.startsWith(prefix))
  .map(([name, value]) => [name.slice(prefix.length), value]));
const accounts = environmentEntries("AccountKeys__");
const guideOrigin = process.env.TYPEON_WORD_GUIDE_ORIGIN;
const guide = guideOrigin ? guideProxy(guideOrigin) : null;
const knowledgeOrigin = process.env.TYPEON_WORD_KNOWLEDGE_ORIGIN;
const knowledge = knowledgeOrigin ? guideProxy(knowledgeOrigin, "knowledge") : null;
const managedOrigin = process.env.TYPEON_WORD_MANAGED_ORIGIN;
const managedAuthorship = managedOrigin ? managedAuthorshipLookup(managedOrigin) : null;
const sensitivityPath = process.env.TYPEON_WORD_SENSITIVITY_POLICY;
const sensitivity = sensitivityPath ? sensitivityMetadata(JSON.parse(await readFile(sensitivityPath, "utf8"))) : null;
const panePolicy = (managedAuthorship ? '<meta name="typeon-managed-authorship" content="required">' : "") +
  (sensitivity ? `<meta name="typeon-word-sensitivity" content="${Buffer.from(JSON.stringify(sensitivity)).toString("base64")}">` : "");
const database = process.env.TYPEON_REPORT_DATABASE;
const reports = database ? (await import("../../services/authorship-reports/index.mjs")).reportService({
  database,
  accounts,
  publicOrigin: process.env.TYPEON_REPORT_ORIGIN ?? "https://localhost:43111",
  assignment: process.env.TYPEON_CANVAS_ASSIGNMENT,
  allowAuthorship: sensitivity ? () => false : managedAuthorship,
}) : null;
const corpusFile = process.env.TYPEON_SOURCE_CORPUS;
const library = corpusFile ? await (await import("../../services/source-matches/index.mjs")).loadSourceLibrary(corpusFile) : null;
const modelDirectory = process.env.TYPEON_WORD_AI_MODEL_DIR;
// Until the pane has an authenticated document-scoped label provider, sensitive deployments do not accept document uploads.
const aiText = modelDirectory && !sensitivity ? (await import("../../services/ai-text/index.mjs")).aiTextService({
  accounts, tiers: environmentEntries("AiTextTiers__"),
  model: await (await import("../../services/ai-text/model.mjs")).openAiTextModel(modelDirectory),
  origin: "https://localhost:43111",
}) : null;

const files = new Set([
  "taskpane.html", "taskpane.css", "taskpane.mjs", "review.mjs", "word-adapter.mjs",
  "authorship.mjs", "authorship-pane.mjs", "managed-authorship.mjs",
  "authorship-report.mjs", "report-pane.mjs", "report-client.mjs", "report-view.mjs", "report-recipient.mjs",
  "source-match-pane.mjs", "source-matches.mjs", "source-match-worker.mjs",
  "ai-text-pane.mjs", "guide-pane.mjs", "knowledge-pane.mjs", "sensitivity.mjs",
  "checker.mjs", "checker-worker.mjs", "writing_engine.wasm", "icon.png",
]);
const types = { html: "text/html; charset=utf-8", css: "text/css; charset=utf-8", mjs: "text/javascript; charset=utf-8", wasm: "application/wasm", png: "image/png" };
const responsePolicy = { "Cache-Control": "no-store", "Permissions-Policy": "clipboard-read=()",
  "Referrer-Policy": "no-referrer", "X-Content-Type-Options": "nosniff" };
const escapeHtml = value => value.replace(/[&<>]/g, char => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;" })[char]);

const server = createServer({ cert: await readFile(cert), key: await readFile(key) }, async (request, response) => {
  try {
    const path = request.url?.split("?")[0] ?? "";
    if (sensitivity && path.startsWith("/api/ai-text/")) {
      response.writeHead(403, responsePolicy).end();
      return;
    }
    if (managedAuthorship && path === "/api/managed-authorship/policy" && request.method === "GET") {
      try {
        const policy = await managedAuthorship(request.headers.authorization);
        response.writeHead(policy ? 200 : 403, { ...responsePolicy, "Content-Type": "application/json" })
          .end(policy ? JSON.stringify(policy) : undefined);
      } catch {
        response.writeHead(503, responsePolicy).end();
      }
      return;
    }
    if (guide && await guide(request, response, path)) return;
    if (knowledge && await knowledge(request, response, path)) return;
    if (aiText && await aiText.handle(request, response, path)) return;
    if (request.method === "GET" && library && path.startsWith("/source-library/")) {
      if (path === "/source-library/corpus.json") {
        response.writeHead(200, { ...responsePolicy, "Content-Type": "application/json; charset=utf-8" }).end(library.catalog);
        return;
      }
      const source = library.source(path.slice("/source-library/".length));
      if (source) {
        const title = escapeHtml(source.title);
        response.writeHead(200, { ...responsePolicy, "Content-Type": types.html,
          "Content-Security-Policy": "default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'" })
          .end('<!doctype html><html lang="en"><meta charset="utf-8"><title>' + title + '</title><main><h1>' + title +
            '</h1><p>' + escapeHtml(source.rights) + '</p><p>' + escapeHtml(source.text) + '</p></main></html>');
        return;
      }
    }
    if (reports && await reports.handle(request, response, path)) return;
    const recipient = Boolean(reports && /^\/reports\/[A-Za-z0-9_-]{32}$/.test(path));
    const name = recipient ? "report.html" : path.slice(1);
    if (request.method !== "GET" || (!recipient && !files.has(name))) {
      response.writeHead(404).end();
      return;
    }
    const headers = { ...responsePolicy, "Content-Type": types[name.split(".").at(-1)] };
    if (recipient) {
      headers["Content-Security-Policy"] = "default-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
      if (!reports.isActive(path.slice("/reports/".length))) {
        headers["Content-Type"] = "text/plain; charset=utf-8";
        response.writeHead(404, headers).end("This Authorship report link is unavailable.");
        return;
      }
    }
    const body = await readFile(new URL(`./dist/${name}`, import.meta.url));
    response.writeHead(200, headers).end(panePolicy && name === "taskpane.html" ?
      body.toString("utf8").replace("</head>", panePolicy + "</head>") : body);
  } catch {
    if (!response.headersSent) response.writeHead(500);
    response.end();
  }
});
server.on("close", () => {
  reports?.close();
  aiText?.close().catch(() => {});
});
server.listen(43111, "127.0.0.1");
