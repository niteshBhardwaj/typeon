// Check the built files without starting a server or accessing a document.
import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { readdirSync } from "node:fs";
import { gunzipSync } from "node:zlib";
import { openChecker } from "../word/checker.mjs";
import { controls, page, read, text, wordModules } from "./companion-markup.mjs";

const hash = bytes => createHash("sha256").update(bytes).digest("hex");
const expected = hash(read("engine/target/wasm32-unknown-unknown/release/writing_engine.wasm"));
const styles = text("shared/review.css").trim();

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

for (const browser of ["chromium", "firefox"]) {
  const dir = "apps/browser/dist/" + browser + "/";
  const source = "apps/browser/";
  const manifest = JSON.parse(text(source + "manifest.json"));
  if (browser === "firefox") {
    delete manifest.storage;
    manifest.action.default_area = "navbar";
    manifest.action.default_icon = "typeon.svg";
    manifest.icons = { 48: "typeon.svg", 96: "typeon.svg" };
    copied(dir, source, ["typeon.svg"]);
    manifest.commands = { _execute_action: { suggested_key: { default: "Alt+Shift+Y" } } };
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
  for (const file of wordModules(word, name, html)) {
    copied(word, "apps/word/", [file]);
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
