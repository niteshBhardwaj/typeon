// Loopback-only browser integration fixture. Only built review assets and synthetic text.
import { createServer } from "node:http";
import { readFile } from "node:fs/promises";

const routes = new Map([["/", "./review.html"], ["/run.mjs", "./run.mjs"],
  ["/docs.html", "../google-docs/dist/Sidebar.html"], ["/office.js", "./office.js"],
  ["/fake-word.mjs", "../word/fake-word.mjs"]]);
for (const [name, directory, files] of [
  ["browser", "browser/dist/chromium", "content.js policy.js sites.mjs background.mjs checker.mjs writing_engine.wasm marks.css"],
  ["word", "word/dist", "taskpane.html taskpane.css taskpane.mjs checker-worker.mjs checker.mjs writing_engine.wasm review.mjs word-adapter.mjs sensitivity.mjs ai-text-pane.mjs authorship-pane.mjs authorship.mjs authorship-report.mjs guide-pane.mjs knowledge-pane.mjs managed-authorship.mjs report-client.mjs report-pane.mjs report-view.mjs source-match-pane.mjs source-match-worker.mjs source-matches.mjs"],
]) {
  for (const file of files.split(" ")) routes.set("/" + name + "/" + file, "../" + directory + "/" + file);
}
const mime = { html: "text/html", js: "text/javascript", mjs: "text/javascript", css: "text/css", wasm: "application/wasm" };
const assets = new Map();
for (const [url, path] of routes) {
  let bytes = await readFile(new URL(path, import.meta.url));
  if (path.endsWith("taskpane.html")) bytes = bytes.toString().replace(
    '<script src="https://appsforoffice.microsoft.com/lib/1/hosted/office.js">',
    '<script type="module" src="/office.js">');
  assets.set(url, { bytes, type: mime[path.split(".").pop()] });
}
export const server = createServer((req, res) => {
  const asset = assets.get(req.url);
  if (!asset || req.method !== "GET") return res.writeHead(404).end();
  res.writeHead(200, { "Content-Type": asset.type + "; charset=utf-8", "Cache-Control": "no-store",
    "Content-Security-Policy": "default-src 'self'; style-src 'self' 'unsafe-inline'; script-src 'self' 'unsafe-inline' 'wasm-unsafe-eval'; frame-ancestors 'self'" });
  res.end(asset.bytes);
});
if (import.meta.main) {
  server.listen(0, "127.0.0.1", () => console.log("http://127.0.0.1:" + server.address().port));
  setTimeout(() => server.close(), 15 * 60_000).unref();
}
