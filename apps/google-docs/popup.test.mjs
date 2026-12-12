import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { runInNewContext } from "node:vm";
import test from "node:test";

const script = await readFile(new URL("native/popup.mjs", import.meta.url), "utf8");
function popup(writeText) {
  let clock = 1000;
  let timeout;
  const document = {
    getElementById(id) { return elements[id]; },
  };
  const elements = Object.fromEntries(["pair", "code", "copy", "code-panel", "status"].map(id => [id, {
    addEventListener(name, fn) { this[name] = fn; },
    focus() { document.activeElement = this; },
    select() { this.selected = true; },
    contains(node) { return node === elements.code || node === elements.copy; },
  }]));
  runInNewContext(script, {
    document, navigator: { clipboard: { writeText } },
    chrome: { runtime: { sendMessage: async () => ({ status: "code", code: "example", expires: clock + 120000 }) } },
    Date: { now: () => clock },
    setTimeout(fn, delay) { timeout = () => { clock += delay; fn(); }; },
  });
  return { ...elements, document, expire: () => timeout() };
}

test("Pairing only copies on request, removes expired codes and returns focus", async () => {
  const copied = [];
  const p = popup(value => copied.push(value));
  await p.pair.click();
  assert.equal(p.pair.hidden, true);
  assert.deepEqual(copied, []);
  await p.copy.click();
  assert.deepEqual(copied, ["example"]);
  assert.match(p.status.textContent, /Code copied/);
  p.expire();
  assert.equal(p.code.value, "");
  assert.equal(p["code-panel"].hidden, true);
  assert.equal(p.document.activeElement, p.pair);
  await p.copy.click();
  assert.deepEqual(copied, ["example"]);
  await p.pair.click();
  assert.equal(p.code.value, "example");
});

test("A blocked clipboard selects the code for manual copying", async () => {
  const p = popup(() => { throw Error("unavailable"); });
  await p.pair.click();
  p.code.selected = false;
  p.copy.focus();
  await p.copy.click();
  assert.equal(p.document.activeElement, p.code);
  assert.equal(p.code.selected, true);
  assert.match(p.status.textContent, /Ctrl\+C/);
});

test("Late clipboard completion cannot announce an expired code", async () => {
  let resolve;
  const p = popup(() => new Promise(done => { resolve = done; }));
  await p.pair.click();
  const request = p.copy.click();
  p.expire();
  resolve();
  await request;
  assert.match(p.status.textContent, /expired/);
});
