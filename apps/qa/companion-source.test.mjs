import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import test from "node:test";
import { Script } from "node:vm";
import { controls, page, read, text, validateMarkup, wordModules } from "./companion-markup.mjs";

test("Word source entry points resolve all controls and the build includes exactly their module graph", () => {
  const dir = "apps/word/";
  const modules = new Set();
  for (const name of ["taskpane", "report"]) {
    const html = page(dir, name + ".html");
    for (const file of wordModules(dir, name, html)) modules.add(file);
  }
  const shipped = [...text(dir + "build.ps1").matchAll(/'([\w-]+\.mjs)'/g)].map(match => match[1]);
  assert.deepEqual(shipped.sort(), [...modules].sort());
});

test("both extension popups resolve their manifest paths, controls and shared assets", () => {
  for (const dir of ["apps/browser/", "apps/google-docs/native/"]) {
    const manifest = JSON.parse(text(dir + "manifest.json"));
    const html = page(dir, manifest.action.default_popup, { "review.css": "shared/review.css" });
    controls(html, text(dir + "popup.mjs"), dir);
    read(dir + manifest.background.service_worker);
    if (manifest.storage) JSON.parse(text(dir + manifest.storage.managed_schema));
  }
});

test("the Docs sidebar has all four packaging slots and resolves each control", () => {
  const html = page("apps/google-docs/", "Sidebar.html");
  const slots = [...html.matchAll(/\/\* TYPEON_(\w+) \*\//g)].map(match => match[1]);
  assert.deepEqual(slots, ["STYLES", "CHECKER", "BINARY", "REVIEW"]);
  controls(html, text("apps/google-docs/review.mjs"), "Docs sidebar");
  new Script(text("apps/google-docs/Code.gs"), { filename: "Code.gs" });
  JSON.parse(text("apps/google-docs/appsscript.json"));
});

test("the shared checker and Docs review code parse together in the sidebar module", () => {
  // Parse without running the sidebar or requiring a compiled engine.
  const html = text("apps/google-docs/Sidebar.html")
    .replace("/* TYPEON_CHECKER */", () => text("apps/word/checker.mjs"))
    .replace("/* TYPEON_BINARY */", 'const typeOnEngine = "";')
    .replace("/* TYPEON_REVIEW */", () => text("apps/google-docs/review.mjs"));
  const module = html.match(/<script type="module">([\s\S]+?)<\/script>/);
  assert.ok(module);
  execFileSync(process.execPath, ["--input-type=module", "--check"], { input: module[1], windowsHide: true });
});

test("missing controls, accessible targets and duplicate IDs fail markup validation", () => {
  const html = '<html lang="en"><p id="state" role="status"></p>';
  assert.throws(() => validateMarkup(html + '<p id="state"></p>', "fixture"), /Duplicate ID/);
  assert.throws(() => validateMarkup(html + '<label for="choice">Choose</label>', "fixture"), /Missing label/);
  assert.throws(() => validateMarkup(html + '<p aria-labelledby="state missing"></p>', "fixture"), /Missing accessible/);
  assert.throws(() => controls('<main data-id="restore-all"></main>', 'document.querySelector("#restore-all")', "fixture"),
    /Missing control restore-all/);
});
