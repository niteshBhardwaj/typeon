import { copyFile, mkdir, readFile, writeFile } from "node:fs/promises";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { gzipSync } from "node:zlib";
import { createHash } from "node:crypto";
import { Script } from "node:vm";

const here = dirname(fileURLToPath(import.meta.url));
const project = join(here, "../..");
const dist = join(here, "dist");
const companion = join(here, "dist-native");
const [template, checker, review, binary] = await Promise.all([
  readFile(join(here, "Sidebar.html"), "utf8"),
  readFile(join(project, "apps/word/checker.mjs"), "utf8"),
  readFile(join(here, "review.mjs"), "utf8"),
  readFile(join(project, "engine/target/wasm32-unknown-unknown/release/writing_engine.wasm")),
]);
const encoded = gzipSync(binary).toString("base64");
const styles = await readFile(join(project, "shared/review.css"), "utf8");
const html = template
  .replace("/* TYPEON_STYLES */", () => styles)
  .replace("/* TYPEON_CHECKER */", () => checker)
  .replace("/* TYPEON_BINARY */", () => `const typeOnEngine = "${encoded}";`)
  .replace("/* TYPEON_REVIEW */", () => review);
if (/\/\* TYPEON_/.test(html) || !WebAssembly.validate(binary))
  throw new Error("Could not package the TypeOn checker");
const server = await readFile(join(here, "Code.gs"), "utf8");
new Script(server, { filename: "Code.gs" });
await Promise.all([mkdir(dist, { recursive: true }), mkdir(companion, { recursive: true })]);
await Promise.all([
  writeFile(join(dist, "Sidebar.html"), html),
  writeFile(join(companion, "review.css"), styles),
  copyFile(join(here, "Code.gs"), join(dist, "Code.gs")),
  copyFile(join(here, "appsscript.json"), join(dist, "appsscript.json")),
  copyFile(join(project, "engine/crates/checker/lexicon/scowl-license.txt"), join(dist, "scowl-license.txt")),
]);
for (const file of ["manifest.json", "background.mjs", "native-docs.mjs", "popup.html", "popup.mjs"]) {
  await copyFile(join(here, "native", file), join(companion, file));
}
console.log(`Packaged Google Docs sidebar in ${dist}`);
console.log(`Packaged Chromium one-click companion in ${companion}`);
console.log(`Sidebar bytes: ${Buffer.byteLength(html)}`);
console.log(`Checker SHA-256: ${createHash("sha256").update(binary).digest("hex")}`);
