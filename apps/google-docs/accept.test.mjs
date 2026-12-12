import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { readFile } from "node:fs/promises";
import test from "node:test";
import { runInNewContext } from "node:vm";
import { gzipSync } from "node:zlib";

const code = await readFile(new URL("Code.gs", import.meta.url), "utf8");
const sidebar = await readFile(new URL("review.mjs", import.meta.url), "utf8");
const ElementType = { BODY_SECTION: "body", PARAGRAPH: "paragraph", LIST_ITEM: "list", TEXT: "text",
  TABLE_CELL: "cell", TABLE_ROW: "row", TABLE: "table" };

function fakeDocs(initial, options = {}) {
  const host = { text: initial, tabId: "tab-a", docId: "doc-a", start: 0, end: initial.length,
    styles: [0], parentType: ElementType.PARAGRAPH, target: null, resets: 0, ...options };
  const body = { getType: () => ElementType.BODY_SECTION, getChildIndex: () => host.paragraphIndex ?? 0,
    getNumChildren: () => 1, getChild: () => parent };
  const parent = { getType: () => host.parentType, getParent: () => body, getChildIndex: () => 0,
    getNumChildren: () => 1, getChild: () => element };
  const element = {
    getType: () => ElementType.TEXT, asText: () => element, getParent: () => parent,
    getText: () => host.text, getTextAttributeIndices: () => host.styles, getLinkUrl: () => host.link ?? null,
    getAttributes: () => host.attributes ?? { BOLD: true },
  };
  const tab = {
    getId: () => host.tabId,
    asDocumentTab: () => ({
      getBody: () => body,
      newRange: () => ({
        addElement(selected, from, toInclusive) {
          assert.equal(selected, element);
          return { build: () => ({ from, to: toInclusive + 1 }) };
        },
      }),
    }),
  };
  const document = {
    getId: () => host.docId, getActiveTab: () => tab,
    getSelection: () => ({ getRangeElements: () => [{
      getElement: () => element, isPartial: () => true,
      getStartOffset: () => host.start, getEndOffsetInclusive: () => host.end - 1,
    }] }),
    setSelection(range) {
      host.resets++;
      host.target = range;
      host.start = range.from;
      host.end = range.to;
    },
  };
  const app = runInNewContext(code + "\n({ readTypeOnSelection, selectTypeOnCorrection, prepareTypeOnCorrection, " +
    "typeOnDocumentTarget, prepareTypeOnNativeCorrection, verifyTypeOnNativeSelection, confirmTypeOnNativeCorrection })", {
    DocumentApp: { getActiveDocument: () => document, ElementType },
    Utilities: {
      DigestAlgorithm: { SHA_256: "sha256" }, Charset: { UTF_8: "utf8" },
      computeDigest: (algorithm, text) => createHash(algorithm).update(text).digest(),
      base64EncodeWebSafe: input => Buffer.from(input).toString("base64url"),
    },
  });
  return { host, app };
}

test("Accept selects the second occurrence after emoji without changing the document", () => {
  const original = "Header. 😀 We was ready. We was ready. Footer.";
  const { host, app } = fakeDocs(original, { start: 8, end: 37, styles: [0, 8, 37] });
  const before = app.readTypeOnSelection();
  const first = before.text.indexOf("was");
  const last = before.text.lastIndexOf("was");
  assert.equal(first, 6);
  assert.equal(last, 20);

  const accepted = app.prepareTypeOnCorrection(before.review, before.review.key, last, last + 3, "were");
  assert.equal(accepted.status, "prepared");
  assert.deepEqual(host.target, { from: 28, to: 31 });
  assert.equal(host.text, original);
  const retry = app.prepareTypeOnCorrection(before.review, accepted.key, last, last + 3, "were");
  assert.equal(retry.status, "prepared");
  assert.equal(retry.key, accepted.key);
});

test("Accept stays within a single formatting run while Go to text can select a complex correction", () => {
  const original = "We was ready.";
  for (const options of [{ styles: [0, 3] }, { styles: [0, 4] }, { styles: [0, 6] },
    { link: "https://example.test/" }]) {
    const { host, app } = fakeDocs(original, options);
    const { review } = app.readTypeOnSelection();
    assert.equal(app.prepareTypeOnCorrection(review, review.key, 3, 6, "were").status, "formatting");
    assert.equal(host.target, null);
    assert.equal(app.selectTypeOnCorrection(review, review.key, 3, 6).status, "selected");
    assert.deepEqual(host.target, { from: 3, to: 6 });
    assert.equal(host.text, original);
  }
});

test("Accept refuses a paragraph boundary and validates replacement text before selecting", () => {
  const original = "😀 We was ready.";
  const { host, app } = fakeDocs(original);
  const { review } = app.readTypeOnSelection();
  assert.equal(app.prepareTypeOnCorrection(review, review.key, 0, 2, "Hi").status, "formatting");
  assert.equal(app.prepareTypeOnCorrection(review, review.key, 6, original.length, "were ready.").status, "formatting");
  assert.equal(app.prepareTypeOnCorrection(review, review.key, 1, 2, "X").status, "changed");
  for (const value of ["we\nwere", "\uD800", "was"])
    assert.equal(app.prepareTypeOnCorrection(review, review.key, 6, 9, value).status, "invalid");
  assert.equal(host.resets, 0);
  assert.equal(app.prepareTypeOnCorrection(review, review.key, 6, 9, "").status, "prepared");
  assert.equal(host.text, original);
});

test("Accept rejects changed passages, document tabs, and selections before either handoff", () => {
  const original = "We was ready. We was ready.";
  for (const mutate of [
    host => { host.text = "We are ready. We was ready."; },
    host => { host.tabId = "tab-b"; },
    host => { host.docId = "doc-b"; },
    host => { host.paragraphIndex = 1; },
    host => { host.start = 14; },
  ]) {
    const { host, app } = fakeDocs(original);
    const { review } = app.readTypeOnSelection();
    mutate(host);
    assert.equal(app.prepareTypeOnCorrection(review, review.key, 3, 6, "were").status, "changed");
    assert.equal(host.resets, 0);
  }

  const { host, app } = fakeDocs(original);
  const { review } = app.readTypeOnSelection();
  const prepared = app.prepareTypeOnCorrection(review, review.key, 3, 6, "were");
  host.start = 17;
  host.end = 20;
  assert.equal(app.prepareTypeOnCorrection(review, prepared.key, 3, 6, "were").status, "changed");
  assert.equal(host.resets, 1);
  assert.equal(host.text, original);
});

class PaneElement {
  children = [];
  listeners = new Map();

  constructor(name, document) { this.name = name; this.document = document; }
  append(...children) {
    for (const child of children) if (child instanceof PaneElement) child.parent = this;
    this.children.push(...children);
  }
  setAttribute(key, value) { this[key] = value; }
  get parentNode() { return this.parent; }
  get nextElementSibling() { return this.parent.children[this.parent.children.indexOf(this) + 1] ?? null; }
  get previousElementSibling() { return this.parent.children[this.parent.children.indexOf(this) - 1] ?? null; }
  remove() { this.parent.children.splice(this.parent.children.indexOf(this), 1); this.parent = null; }
  insertBefore(entry, next) {
    entry.parent = this;
    this.children.splice(next ? this.children.indexOf(next) : this.children.length, 0, entry);
  }
  replaceChildren() {
    for (const child of this.children) if (child instanceof PaneElement) child.parent = null;
    this.children = [];
  }
  addEventListener(event, callback) { this.listeners.set(event, callback); }
  async emit(event, args) { await this.listeners.get(event)?.(args); }
  querySelector(selector) { return this.querySelectorAll(selector)[0]; }
  querySelectorAll(selector) {
    return this.children.flatMap(child => child instanceof PaneElement ?
      [...(child.name === selector ? [child] : []), ...child.querySelectorAll(selector)] : []);
  }
  focus() { this.document.activeElement = this; }
  select() { this.selectionStart = 0; this.selectionEnd = this.value.length; }
}

async function fakeSidebar(app, writeText, sendMessage, replacements = ["were"], clock = { setTimeout, clearTimeout }, extraSuggestions = []) {
  const document = { getElementById: id => pane.get(id), createElement: name => new PaneElement(name, document),
    addEventListener(name, listener) { this[name] = listener; }, hidden: false };
  const pane = new Map(["check", "clear", "status", "results", "restore", "restore-all", "clipboard", "replacement", "return-to-correction",
    "native-connection", "native-form", "native-code", "native-connect", "native-status"]
    .map(id => [id, document.createElement(id)]));
  const get = document.getElementById;
  let focuses = 0;
  await runInNewContext("(async () => {\n" + sidebar + "\n})()", {
    document,
    google: {
      script: {
        host: { editor: { focus() { focuses++; } } },
        run: {
          withSuccessHandler(resolve) {
            return { withFailureHandler: reject => Object.fromEntries(Object.entries(app).map(([name, invoke]) =>
              [name, (...args) => Promise.resolve().then(() => invoke(...args)).then(resolve, reject)])) };
          },
        },
      },
    },
    navigator: { clipboard: { writeText } },
    atob, Blob, DecompressionStream, Response, ...clock, crypto,
    chrome: sendMessage && { runtime: { sendMessage } },
    typeOnEngine: gzipSync(Buffer.from([0])).toString("base64"),
    openChecker: async () => request => {
      return { ...request, suggestions: extraSuggestions.concat([...request.text.matchAll(/was/g)].map(({ index: start }) =>
        ({ start, end: start + 3, original: "was", replacements }))) };
    },
  });
  if (sendMessage) {
    get("native-code").value = "abcdefghijklmnopabcdefghijklmnop." + "a".repeat(32);
    await get("native-form").emit("submit", { isTrusted: true, preventDefault() {} });
  }
  await get("check").emit("click");
  const accept = get("results").querySelectorAll("button").find(button => button.textContent === (sendMessage ? "Accept" : "Prepare edit"));
  return { get, accept, document, focuses: () => focuses };
}

function sidebarClock() {
  const pending = new Set();
  return {
    setTimeout(action, delay) {
      assert.equal(delay, 15_000);
      pending.add(action);
      return action;
    },
    clearTimeout(action) { pending.delete(action); },
    expire() {
      assert.equal(pending.size, 1);
      [...pending][0]();
    },
    idle() { assert.equal(pending.size, 0); },
  };
}

test("a timed-out Docs read releases Check and a late reply cannot erase the retry", async () => {
  const { app } = fakeDocs("We was ready.");
  const clock = sidebarClock();
  let complete;
  const read = app.readTypeOnSelection;
  const pane = await fakeSidebar(app, null, null, ["were"], clock);
  clock.idle();
  app.readTypeOnSelection = () => new Promise(resolve => { complete = resolve; });
  const pending = pane.get("check").emit("click");
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(pane.get("check").disabled, true);
  clock.expire();
  await pending;
  clock.idle();
  assert.equal(pane.get("check").disabled, false);
  assert.match(pane.get("status").textContent, /couldn’t check/);
  app.readTypeOnSelection = read;
  await pane.get("check").emit("click");
  complete({ status: "empty" });
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(pane.get("results").children.length, 1);
  assert.equal(pane.get("status").textContent, "1 suggestion");
  clock.idle();
});

test("a lost Docs edit reply blocks duplicate writes and tells the user to verify the document", async () => {
  const { app } = fakeDocs("We was ready.");
  const clock = sidebarClock();
  const attempts = [];
  const pane = await fakeSidebar(app, null, (_, request, reply) => {
    if (request.type === "connect") reply({ status: "connected", token: "paired" });
    else attempts.push(reply);
  }, ["were"], clock);
  const pending = pane.accept.emit("click", { isTrusted: true });
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(attempts.length, 1);
  clock.expire();
  await pending;
  clock.idle();
  assert.equal(pane.get("check").disabled, false);
  assert.equal(pane.get("results").children.length, 0);
  assert.match(pane.get("status").textContent, /Check the document before trying again/);
  attempts[0]({ status: "dispatched" });
  await pane.accept.emit("click", { isTrusted: true });
  assert.equal(attempts.length, 1);
  assert.match(pane.get("status").textContent, /couldn’t confirm/);
});

test("Docs checks the actual edit when the extension returns an empty reply", async () => {
  const { app, host } = fakeDocs("We was ready.");
  let applied = 0;
  const pane = await fakeSidebar(app, null, (_, request, reply) => {
    if (request.type === "connect") return reply({ status: "connected", token: "paired" });
    applied++;
    host.text = "We were ready.";
    reply(undefined);
  });
  await pane.accept.emit("click", { isTrusted: true });
  assert.match(pane.get("status").textContent, /Correction applied/);
  assert.equal(pane.get("results").children.length, 0);
  assert.equal(applied, 1);
});

test("Docs clears a moved selection but keeps manual paste available on a declined dispatch", async () => {
  for (const status of ["focus-changed", "unavailable", "busy"]) {
    const { app } = fakeDocs("We was ready.");
    const pane = await fakeSidebar(app, null, (_, request, reply) => {
      reply(request.type === "connect" ? { status: "connected", token: "paired" } : { status });
    });
    await pane.accept.emit("click", { isTrusted: true });
    const moved = status === "focus-changed";
    assert.equal(pane.get("results").children.length, moved ? 0 : 1);
    assert.match(pane.get("status").textContent, moved ? /lost focus/ : /Paste manually/);
    assert.equal(pane.get("check").disabled, false);
  }
});

test("Docs ignores broken suggestions and keeps emoji intact at preview edges", async () => {
  const prefix = "a".repeat(27);
  const suffix = "b".repeat(27);
  const text = "😀" + prefix + "was" + suffix + "😀";
  const { app } = fakeDocs(text);
  const invalid = { original: text[0], start: 0, end: 1, replacements: ["broken"] };
  const pane = await fakeSidebar(app, null, null, ["were"], undefined, [null, invalid]);
  assert.equal(pane.get("results").children.length, 1);
  const context = pane.get("results").querySelector("strong").parent;
  assert.equal(context.textContent, prefix);
  assert.equal(context.children[1], suffix);
  assert.equal(pane.get("status").textContent, "1 suggestion");
});

test("Docs serializes pairing, including keyboard resubmission, with review actions", async () => {
  const { app } = fakeDocs("We was ready.");
  let connections = 0;
  let finish;
  const { get, accept } = await fakeSidebar(app, () => {}, (_, request, callback) => {
    assert.equal(request.type, "connect");
    if (++connections === 1) callback({ status: "connected", token: "first" });
    else finish = callback;
  });
  get("native-code").value = "abcdefghijklmnopabcdefghijklmnop." + "b".repeat(32);
  const connect = () => get("native-form").emit("submit", { isTrusted: true, preventDefault() {} });
  const pending = connect();
  assert.equal(get("check").disabled, true);
  assert.equal(get("native-code").disabled, true);
  assert.equal(accept.disabled, true);
  await connect();
  await get("check").emit("click");
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(connections, 2);
  finish({ status: "expired" });
  await pending;
  assert.equal(get("check").disabled, false);
  assert.equal(get("native-code").disabled, false);
  assert.equal(accept.disabled, false);
  assert.equal(get("results").querySelector("button"), accept);
  assert.match(get("native-status").textContent, /fresh pairing code/);
});

test("Docs restores all in order and ignores actions from a detached card", async () => {
  const { app } = fakeDocs("We was ready. We was ready.");
  const copies = [];
  const { get, document } = await fakeSidebar(app, value => copies.push(value), null, ["were", "had been"]);
  const [first, second] = get("results").children;
  const find = (entry, label) => entry.querySelectorAll("button").find(button => button.textContent === label);
  const choice = first.querySelector("select");
  choice.selectedIndex = 1;
  await choice.emit("change");
  await find(first, "Dismiss").emit("click");
  assert.equal(get("restore-all").hidden, true);
  await find(first, "Copy suggestion").emit("click");
  assert.deepEqual(copies, []);
  await find(second, "Dismiss").emit("click");
  assert.equal(document.activeElement, get("restore"));
  assert.equal(get("restore-all").hidden, false);
  await get("restore-all").emit("click");
  assert.deepEqual(get("results").children, [first, second]);
  assert.equal(document.activeElement, find(second, "Prepare edit"));
  assert.equal(get("restore").hidden, true);
  await find(first, "Copy suggestion").emit("click");
  assert.deepEqual(copies, ["had been"]);
});

test("Docs releases a stalled clipboard request without sending the writer back to paste", async () => {
  for (const action of ["Prepare edit", "Copy suggestion"]) {
    const { app } = fakeDocs("We was ready.");
    const clock = sidebarClock();
    let finish;
    const pane = await fakeSidebar(app, () => new Promise(resolve => { finish = resolve; }), null, ["were"], clock);
    const button = pane.get("results").querySelectorAll("button").find(control => control.textContent === action);
    const pending = button.emit("click");
    await new Promise(resolve => setImmediate(resolve));
    clock.expire();
    await pending;
    assert.equal(pane.get("check").disabled, false);
    assert.equal(pane.get("replacement").value, "were");
    assert.match(pane.get("status").textContent, /Ctrl\+C/);
    await pane.get("check").emit("click");
    finish();
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(pane.get("status").textContent, "1 suggestion");
    assert.equal(pane.focuses(), 0);
    clock.idle();
  }
});

test("a pairing reply after hiding the Docs tab cannot authorize a fresh selection", async () => {
  const { app } = fakeDocs("We was ready.");
  let finish;
  const pane = await fakeSidebar(app, null, (_, request, callback) => {
    if (!finish) { finish = true; callback({ status: "expired" }); }
    else finish = callback;
  });
  const connecting = pane.get("native-form").emit("submit", { isTrusted: true, preventDefault() {} });
  await new Promise(resolve => setImmediate(resolve));
  pane.document.hidden = true;
  pane.document.visibilitychange();
  pane.document.hidden = false;
  finish({ status: "connected", token: "obsolete" });
  await connecting;
  await pane.get("check").emit("click");
  assert.equal(pane.get("results").querySelector("button").textContent, "Prepare edit");
});

test("Docs restores the right occurrence and uses its chosen alternative in copy and paste", async () => {
  const { app, host } = fakeDocs("We was ready. We was ready.");
  const copies = [];
  const { get } = await fakeSidebar(app, value => copies.push(value), null,
    ["were", null, "was", "bad\nvalue", "had been", "had been"]);
  const results = get("results");
  const [first, second] = results.children;
  const find = (entry, label) => entry.querySelectorAll("button").find(button => button.textContent === label);
  const choice = second.querySelector("select");
  assert.deepEqual(choice.children.map(node => node.textContent), ["were", "had been"]);
  choice.selectedIndex = 1;
  await choice.emit("change");
  assert.equal(second.querySelectorAll("p").find(node => node["aria-live"]).textContent, "Replace with had been");
  await find(first, "Dismiss").emit("click");
  await find(second, "Dismiss").emit("click");
  assert.equal(results.children.length, 0);
  await get("restore").emit("click");
  await get("restore").emit("click");
  assert.equal(results.children[1], second);
  assert.equal(get("restore").hidden, true);
  await find(second, "Copy suggestion").emit("click");
  await find(second, "Prepare edit").emit("click");
  assert.deepEqual(copies, ["had been", "had been"]);
  assert.deepEqual(host.target, { from: 17, to: 20 });
});

test("Docs discards previous dismissals and supports deletion without copying empty text", async () => {
  const { app } = fakeDocs("We was ready.");
  const { get } = await fakeSidebar(app, () => assert.fail("should not copy"), null, ["were", ""]);
  await get("results").querySelectorAll("button").find(node => node.textContent === "Dismiss").emit("click");
  await get("check").emit("click");
  assert.equal(get("restore").disabled, true);
  const choice = get("results").querySelector("select");
  choice.selectedIndex = 1;
  await choice.emit("change");
  assert.equal(get("results").querySelectorAll("button").find(node => node.textContent === "Copy suggestion").hidden, true);
  await get("results").querySelector("button").emit("click");
  assert.match(get("status").textContent, /Press Delete/);
});

test("the sidebar stages a verified clipboard correction and returns focus for native paste", async () => {
  const original = "We was ready.";
  const { app, host } = fakeDocs(original);
  const copies = [];
  const pane = await fakeSidebar(app, wording => { copies.push(wording); });
  await pane.accept.emit("click");
  assert.deepEqual(copies, ["were"]);
  assert.deepEqual(host.target, { from: 3, to: 6 });
  assert.equal(host.resets, 2);
  assert.equal(host.text, original);
  assert.equal(pane.focuses(), 1);
  assert.match(pane.get("status").textContent, /Ctrl\+Shift\+V.*Ctrl\+Z/);
  assert.equal(pane.get("results").children.length, 0);
});

test("changing tabs during clipboard preparation blocks the editor handoff", async () => {
  const { app, host } = fakeDocs("We was ready.");
  const pane = await fakeSidebar(app, () => { host.tabId = "tab-b"; });
  await pane.accept.emit("click");
  assert.equal(host.resets, 1);
  assert.equal(pane.focuses(), 0);
  assert.match(pane.get("status").textContent, /changed/);
});

test("when the sidebar cannot write to the clipboard, copying and returning still checks the original target", async () => {
  const { app, host } = fakeDocs("We was ready.");
  const pane = await fakeSidebar(app, () => { throw new Error("Clipboard unavailable"); });
  await pane.accept.emit("click");
  const returnButton = pane.get("return-to-correction");
  assert.equal(pane.get("replacement").value, "were");
  assert.equal(returnButton.hidden, false);
  assert.equal(returnButton.disabled, true);
  assert.equal(pane.focuses(), 0);
  await pane.get("replacement").emit("copy", { isTrusted: false });
  assert.equal(returnButton.disabled, true);
  await pane.get("replacement").emit("copy", { isTrusted: true });
  assert.equal(returnButton.disabled, false);
  await returnButton.emit("click");
  assert.equal(pane.focuses(), 1);
  assert.equal(host.resets, 2);
  assert.match(pane.get("status").textContent, /Press Ctrl\+Shift\+V/);
});

test("native confirmation checks the expected text and original formatting at the saved element", () => {
  const { app, host } = fakeDocs("We was ready.");
  const { review } = app.readTypeOnSelection();
  const prepared = app.prepareTypeOnNativeCorrection(review, review.key, 3, 6, "were");
  assert.equal(prepared.status, "prepared");
  assert.equal(app.verifyTypeOnNativeSelection(prepared.edit, prepared.key).status, "ready");
  assert.equal(app.confirmTypeOnNativeCorrection(prepared.edit).status, "pending");
  host.text = "We were ready.";
  host.start = host.end = 7; // An editor moves the caret after inserting text.
  assert.equal(app.confirmTypeOnNativeCorrection(prepared.edit).status, "applied");
  host.attributes = { BOLD: false };
  assert.equal(app.confirmTypeOnNativeCorrection(prepared.edit).status, "changed");
});

test("paired Accept dispatches exactly once and checks the edit without touching the clipboard", async () => {
  const { app, host } = fakeDocs("We was ready.");
  const messages = [];
  const sidebar = await fakeSidebar(app, () => assert.fail("the native route uses no clipboard"), (_, request, callback) => {
    messages.push(request);
    if (request.type === "connect") { callback({ status: "connected", token: "paired" }); return; }
    assert.equal(request.documentId, "doc-a");
    assert.equal(request.docsTab, "tab-a");
    host.text = host.text.slice(0, host.start) + request.text + host.text.slice(host.end);
    callback({ status: "dispatched" });
  }, ["were", "had been"]);
  const choice = sidebar.get("results").querySelector("select");
  choice.selectedIndex = 1;
  await choice.emit("change");
  await sidebar.accept.emit("click", { isTrusted: false });
  assert.equal(messages.length, 1);
  await sidebar.accept.emit("click", { isTrusted: true });
  assert.deepEqual(messages.map(request => request.type), ["connect", "apply"]);
  assert.equal(messages[1].text, "had been");
  assert.equal(host.text, "We had been ready.");
  assert.equal(sidebar.focuses(), 1);
  assert.match(sidebar.get("status").textContent, /Correction applied.*Ctrl\+Z/);
});
