// Check the built files without starting a server or accessing a document.
import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { readFileSync, readdirSync } from "node:fs";
import { gunzipSync } from "node:zlib";
import { openChecker } from "../word/checker.mjs";

const read = name => readFileSync(new URL("../../" + name, import.meta.url));
const text = name => read(name).toString("utf8").replaceAll("\r\n", "\n");
const hash = bytes => createHash("sha256").update(bytes).digest("hex");
const expected = hash(read("engine/target/wasm32-unknown-unknown/release/writing_engine.wasm"));
const styles = text("shared/review.css").trim();

function page(dir, name) {
  const html = text(dir + name);
  assert.match(html, /<html lang="en"/);
  assert.match(html, /role="status"/);
  const ids = [...html.matchAll(/\bid="([^"]+)"/g)].map(match => match[1]);
  assert.equal(new Set(ids).size, ids.length, "Duplicate ID in " + dir + name);
  for (const [, id] of html.matchAll(/<label for="([^"]+)"/g))
    assert.ok(ids.includes(id), "Missing label target " + id);
  for (const [, path] of html.matchAll(/<(?:script|link)\b[^>]*?\b(?:src|href)="([^"]+)"/g))
    if (!path.startsWith("https://")) read(dir + path.replace(/^\//, ""));
  return html;
}

const everyday = text("fixtures/everyday-english.tsv").trimEnd().split("\n").slice(1).map(row => {
  const fields = row.split("\t");
  assert.equal(fields.length, 2, "Expected input and corrected text");
  return fields;
});
assert.ok(everyday.length, "Missing everyday English regression cases");

async function exercise(label, wasm) {
  assert.equal(hash(wasm), expected, label + " has a stale checker");
  const check = await openChecker(wasm);
  const example = [
    "👋 Here is the example.", "~~~~text", "I recieved a file.", "~~~",
    "I recieved another file.", "~~~~", "> I recieved your message.", "",
  ].join("\r\n");
  const samples = [
    ...everyday,
    [example + "I recieved your letter.", example + "I received your letter."],
    ["🍀 Did you went there?", "🍀 Did you go there?"],
    ["I should of went home.", "I should have gone home."],
    ["We use the app's api.", "We use the app's api."],
    ["The offer I had went away.", "The offer I had went away."],
    ["i'll call you. We have ate lunch.", "I'll call you. We have eaten lunch."],
  ];
  const emphasis = [
    ["Great news!!", "Great news!", { tone: true }],
    ["Great news!!", "Great news!!", { tone: false }],
    ["Great news!!", "Great news!!", { tone: true, punctuation: false }],
    ["Are you sure??", "Are you sure?", { tone: true }],
    ["Send the report by Friday!!", "Please send the report by Friday.", { tone: true }],
  ];
  let revision = 0;
  for (const languageMode of [undefined, "auto"]) {
    for (const [input, output, preferences] of [...samples, ...emphasis]) {
      const request = { schemaVersion: 1, editorId: "package", paragraphId: label, revision: ++revision,
        text: input, locale: "en-US", preferencesVersion: revision, languageMode, preferences };
      const result = check(request);
      if (input === output) assert.equal(result.suggestions.length, 0, input);
      let corrected = input;
      for (const s of [...result.suggestions].reverse()) {
        assert.equal(corrected.slice(s.start, s.end), s.original);
        corrected = corrected.slice(0, s.start) + s.replacements[0] + corrected.slice(s.end);
      }
      assert.equal(corrected, output, label + " on " + input);
      if (input !== output) {
        const second = check({ ...request, revision: ++revision, text: corrected });
        assert.deepEqual(second.suggestions, [], label + " suggested another change to " + corrected);
      }
    }
  }
  console.log("PASS", label, samples.length + emphasis.length, "examples in each of two language modes");
}

function copied(dir, source, files) {
  for (const file of files)
    assert.equal(hash(read(dir + file)), hash(read(source + file)), "Stale package file " + dir + file);
}

function combinedStyles(dir, source, name) {
  assert.equal(text(dir + name).trim(), (text(source + name) + styles).trim(), "Stale styles in " + dir + name);
}

function controls(html, script, name) {
  for (const [, id] of script.matchAll(/document\.(?:querySelector\("#|getElementById\(")([\w-]+)"\)/g))
    assert.ok(html.includes('id="' + id + '"'), "Missing control " + id + " used by " + name);
}

for (const browser of ["chromium", "firefox"]) {
  const dir = "apps/browser/dist/" + browser + "/";
  const source = "apps/browser/";
  const manifest = JSON.parse(text(source + "manifest.json"));
  if (browser === "firefox") {
    delete manifest.storage;
    manifest.background = { scripts: [manifest.background.service_worker], type: "module" };
    manifest.browser_specific_settings = { gecko: { id: "companion@typeon.local",
      strict_min_version: "140.0", data_collection_permissions: { required: ["none"] } } };
  }
  assert.deepEqual(JSON.parse(text(dir + "manifest.json")), manifest, "Unexpected manifest in " + dir);
  copied(dir, source, ["content.js", "policy.js", "background.mjs", "sites.mjs", "popup.html", "popup.mjs",
    "marks.css", "managed-policy.json"]);
  copied(dir, "apps/word/", ["checker.mjs"]);
  combinedStyles(dir, source, "popup.css");
  controls(page(dir, manifest.action.default_popup), text(dir + "popup.mjs"), dir + "popup.mjs");
  await exercise(browser, read(dir + "writing_engine.wasm"));
}

const word = "apps/word/dist/";
const modules = new Set();
for (const name of ["taskpane", "report"]) {
  copied(word, "apps/word/", [name + ".html"]);
  const html = page(word, name + ".html");
  // Follow the local module imports and worker URLs used by both Word entry points.
  const entries = [...html.matchAll(/<script type="module" src="\/?([\w-]+\.mjs)"/g)].map(m => m[1]);
  assert.ok(entries.length, "Missing module entry for " + name);
  const files = new Set(entries);
  for (const file of files) {
    copied(word, "apps/word/", [file]);
    const script = text(word + file);
    controls(html, script, file);
    for (const [, dependency] of script.matchAll(/(?:from\s+|import\s+|new URL\()["']\.\/([\w-]+\.mjs)["']/g))
      files.add(dependency);
    modules.add(file);
  }
}
const packaged = readdirSync(new URL("../word/dist/", import.meta.url)).filter(file => file.endsWith(".mjs"));
assert.deepEqual(packaged.sort(), [...modules].sort(), "Unexpected Word modules");
combinedStyles(word, "apps/word/", "taskpane.css");
copied(word, "apps/word/", ["icon.png"]);
console.log("PASS Word task pane and report,", modules.size, "modules");
await exercise("Word", read(word + "writing_engine.wasm"));

const native = "apps/google-docs/dist-native/";
copied(native, "apps/google-docs/native/", ["manifest.json", "popup.mjs", "popup.html", "native-docs.mjs", "background.mjs"]);
assert.equal(text(native + "review.css").trim(), styles);
controls(page(native, "popup.html"), text(native + "popup.mjs"), "Docs pairing popup");
console.log("PASS Docs pairing extension");

const docs = "apps/google-docs/dist/";
copied(docs, "apps/google-docs/", ["Code.gs", "appsscript.json"]);
const sidebar = page(docs, "Sidebar.html");
const encoded = sidebar.match(/const typeOnEngine = "([^"]+)"/)?.[1];
assert.ok(encoded, "Missing embedded Docs checker");
const template = text("apps/google-docs/Sidebar.html")
  .replace("/* TYPEON_STYLES */", () => text("shared/review.css"))
  .replace("/* TYPEON_CHECKER */", () => text("apps/word/checker.mjs"))
  .replace("/* TYPEON_BINARY */", () => 'const typeOnEngine = "' + encoded + '";')
  .replace("/* TYPEON_REVIEW */", () => text("apps/google-docs/review.mjs"));
assert.equal(hash(sidebar), hash(template), "Stale Docs sidebar");
await exercise("Docs", gunzipSync(Buffer.from(encoded, "base64")));
console.log("Release checker SHA-256", expected);
