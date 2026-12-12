import assert from "node:assert/strict";
import { readFileSync } from "node:fs";

export const read = name => readFileSync(new URL("../../" + name, import.meta.url));
export const text = name => read(name).toString("utf8").replaceAll("\r\n", "\n");

export function page(dir, name, assets = {}) {
  const html = text(dir + name);
  validateMarkup(html, dir + name);
  for (const [, path] of html.matchAll(/<(?:script|link)\b[^>]*?\b(?:src|href)="([^"]+)"/g))
    if (!path.startsWith("https://")) read(assets[path] ?? dir + path.replace(/^\//, ""));
  return html;
}

export function validateMarkup(html, name) {
  assert.match(html, /<html lang="en"/);
  assert.match(html, /role="status"/);
  const ids = [...html.matchAll(/\sid="([^"]+)"/g)].map(match => match[1]);
  assert.equal(new Set(ids).size, ids.length, "Duplicate ID in " + name);
  for (const [, id] of html.matchAll(/<label\b[^>]*\sfor="([^"]+)"/g))
    assert.ok(ids.includes(id), "Missing label target " + id);
  for (const [, refs] of html.matchAll(/\baria-(?:controls|describedby|labelledby)="([^"]+)"/g))
    for (const id of refs.split(/\s+/)) assert.ok(ids.includes(id), "Missing accessible target " + id);
}

export function controls(html, script, name) {
  const ids = new Set([...html.matchAll(/\sid="([^"]+)"/g)].map(match => match[1]));
  for (const [, id] of script.matchAll(/document\.(?:querySelector\("#|getElementById\(")([\w-]+)"\)/g))
    assert.ok(ids.has(id), "Missing control " + id + " used by " + name);
}

export function wordModules(word, name, html) {
  // Follow the local module imports and worker URLs used by both Word entry points.
  const entries = [...html.matchAll(/<script type="module" src="\/?([\w-]+\.mjs)"/g)].map(m => m[1]);
  assert.ok(entries.length, "Missing module entry for " + name);
  const files = new Set(entries);
  for (const file of files) {
    const script = text(word + file);
    controls(html, script, file);
    for (const [, dependency] of script.matchAll(/(?:from\s+|import\s+|new URL\()["']\.\/([\w-]+\.mjs)["']/g))
      files.add(dependency);
  }
  return files;
}
