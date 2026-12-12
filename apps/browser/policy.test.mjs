import { readFile } from "node:fs/promises";
import { test } from "node:test";
import assert from "node:assert/strict";
import { runInNewContext } from "node:vm";
import "./policy.js";
import { openChecker } from "../word/checker.mjs";

const { capture, getOrigin, allowed, maxLength, managedPolicy, redactText, safeSuggestions, readSettings,
  reviewScope, sameSnapshot, suggestionRange, nativeEditRange } =
  globalThis.TypeOnBrowserPolicy;
const origin = "http://localhost:8080";
const on = { desktopExcluded: true, allowedOrigins: [origin] };
const doc = field => ({ activeElement: field, hidden: false, hasFocus: () => true });
const input = overrides => ({
  isConnected: true, closest: () => null, matches: () => false, tagName: "INPUT",
  getAttribute(name) { return name === "autocomplete" ? this.autocomplete : null; },
  type: "text", selectionStart: 17, value: "We was ready. A", ...overrides,
});

test("requires the exact origin and explicit desktop exclusion", () => {
  assert.equal(getOrigin(origin + "/here"), origin);
  assert.equal(getOrigin("about:blank"), null);
  assert.equal(getOrigin("file:///example"), null);
  assert.equal(allowed(origin, on), true);
  assert.equal(allowed("http://localhost:8081", on), false);
  assert.equal(allowed(origin, { ...on, desktopExcluded: false }), false);
});

test("password, credential, read-only, disabled, and excluded fields never reach the value getter", () => {
  function mustNotRead(overrides, settings = on, documentState = {}) {
    const field = input(overrides);
    Object.defineProperty(field, "value", { get: () => assert.fail("protected text read") });
    assert.equal(capture({ ...doc(field), ...documentState }, origin, settings), null);
  }
  mustNotRead({ type: "password" });
  mustNotRead({ autocomplete: "section-login current-password" });
  mustNotRead({ autocomplete: "one-time-code" });
  mustNotRead({ autocomplete: "billing cc-number" });
  mustNotRead({ readOnly: true });
  mustNotRead({ matches: () => true });
  mustNotRead({ closest: () => ({}) });
  mustNotRead({}, { ...on, excludedOrigins: [origin] });
  mustNotRead({}, { ...on, desktopExcluded: false });
  mustNotRead({}, on, { hidden: true });
  mustNotRead({}, on, { hasFocus: () => false });
});

test("limits analysis to the caret paragraph in a textarea", () => {
  const field = input({ tagName: "TEXTAREA", value: "First line\nWe was ready.\nLast line", selectionStart: 18 });
  assert.equal(capture(doc(field), origin, on).text, "We was ready.");
  field.value = "x".repeat(maxLength + 1);
  assert.equal(capture(doc(field), origin, on), null);
});

function markup(tagName, properties, ...childNodes) {
  const node = {
    nodeType: 1, tagName, childNodes, isConnected: true, isContentEditable: true,
    checkVisibility() { return !this.cssHidden; },
    getAttribute(name) {
      if (name === "autocomplete") return this.autocomplete ?? null;
      if (name === "contenteditable" && this.editingHost) return "true";
      return this.attributes?.[name] ?? null;
    },
    matches(selector) {
      return selector.split(",").some(part => {
        const match = part.match(/^([\w-]+)?(?:\.([\w-]+))?((?:\[[^\]]+\])*)$/);
        if (!match) return false;
        const [, tag, cssClass, attributes] = match;
        if (tag && tag.toUpperCase() !== this.tagName || cssClass && !this.classes?.includes(cssClass)) return false;
        const tokens = [...attributes.matchAll(/\[([\w-]+)(?:(\*)?="([^"]*)"( i)?)?\]/g)];
        return tokens.map(([raw]) => raw).join("") === attributes && tokens.every(([, name, contains, value, ignoreCase]) => {
          const actual = this.getAttribute(name);
          if (value === undefined) return actual !== null;
          if (!contains) return actual === value;
          return ignoreCase ? actual?.toLowerCase().includes(value.toLowerCase()) : actual?.includes(value);
        });
      });
    },
    closest(selector) {
      for (let element = this; element; element = element.parentElement) {
        if (element.matches(selector) || selector.includes("[hidden]") && element.ignored)
          return element;
      }
      return null;
    },
    querySelector(selector) {
      for (const child of this.childNodes) {
        if (child.matches?.(selector)) return child;
        const descendant = child.querySelector?.(selector);
        if (descendant) return descendant;
      }
      return null;
    },
    contains(other) {
      for (let element = other; element; element = element.parentElement)
        if (element === this) return true;
      return false;
    },
    ...properties,
  };
  for (const child of childNodes) child.parentElement = node;
  return node;
}

const writing = text => ({ nodeType: 3, length: text.length, data: text });
const unreadable = () => ({ nodeType: 3, get length() { assert.fail("unapproved text length read"); },
  get data() { assert.fail("unapproved text read"); } });

function richPage(anchor, ...children) {
  const field = markup("DIV", { editingHost: true }, ...children);
  return {
    ...doc(field), getSelection: () => ({ focusNode: anchor }),
    defaultView: { getComputedStyle: element => ({ display: element.display ?? "inline" }) },
    queryCommandSupported: command => command === "insertText",
    createRange: () => ({
      setStart(node, offset) { Object.assign(this, { startContainer: node, startOffset: offset }); },
      setEnd(node, offset) { Object.assign(this, { endContainer: node, endOffset: offset }); },
    }),
  };
}

test("rich text maps UTF-16 spans across formatting and skips neighboring paragraphs and line breaks", () => {
  const prefix = writing("😀 We w");
  const emphasis = writing("as");
  const last = writing(" ready.");
  const paragraph = markup("P", {}, prefix, markup("STRONG", {}, emphasis), last, markup("BR", {}), unreadable());
  const page = richPage(emphasis, paragraph, markup("P", {}, unreadable()));
  const snapshot = capture(page, origin, on);
  assert.equal(snapshot.text, "😀 We was ready.");
  const issue = { start: 6, end: 9, original: "was", replacements: ["were"] };
  const range = suggestionRange(page, snapshot, issue);
  assert.equal(range.startContainer, prefix);
  assert.equal(range.startOffset, 6);
  assert.equal(range.endContainer, emphasis);
  assert.equal(range.endOffset, 2);
  assert.equal(nativeEditRange(page, snapshot, issue), null);
});

test("accept is offered inside one rich text run, with a copy fallback at formatting boundaries and links", () => {
  const emphasis = writing("We was ready.");
  const linked = writing(" They was late.");
  const paragraph = markup("LI", {}, markup("B", {}, emphasis), markup("A", {}, linked));
  const page = richPage(emphasis, paragraph);
  const snapshot = capture(page, origin, on);
  const range = nativeEditRange(page, snapshot, { start: 3, end: 6, replacements: ["were"] });
  assert.equal(range.startContainer, emphasis);
  assert.equal(range.startOffset, 3);
  assert.equal(range.endOffset, 6);
  assert.equal(nativeEditRange(page, snapshot, { start: 0, end: 2, replacements: ["They"] }), null);
  const last = snapshot.text.lastIndexOf("was");
  assert.equal(nativeEditRange(page, snapshot, { start: last, end: last + 3, replacements: ["were"] }), null);
  assert.equal(nativeEditRange(page, snapshot, { start: 3, end: 6, replacements: ["\n\n"] }), null);
});

test("rich capture rejects protected, hidden and unknown descendants before reading any text", () => {
  for (const child of [
    markup("SPAN", { ignored: true }, unreadable()),
    markup("SPAN", { cssHidden: true }, unreadable()),
    markup("SPAN", { autocomplete: "one-time-code" }, unreadable()),
    markup("SPAN", { editingHost: true }, unreadable()),
    markup("SPAN", { isContentEditable: false }, unreadable()),
    markup("SPAN", { display: "block" }, unreadable()),
    markup("BUTTON", {}, unreadable()),
  ]) {
    const before = unreadable();
    const page = richPage(before, markup("P", {}, before, child));
    assert.equal(capture(page, origin, on), null);
  }
  const text = unreadable();
  const page = richPage(text, markup("P", {}, text));
  assert.equal(capture(page, origin, { ...on, excludedOrigins: [origin] }), null);
});

test("equal wording in a different paragraph, segment or DOM run cannot reuse a review", () => {
  const first = writing("We was ready.");
  const repeat = writing(first.data);
  const neighbor = writing(first.data);
  const paragraph = markup("P", {}, first, markup("BR", {}), repeat);
  const page = richPage(first, paragraph, markup("P", {}, neighbor));
  const snapshot = capture(page, origin, on);
  assert.equal(sameSnapshot(snapshot, capture(page, origin, on)), true);
  for (const focusNode of [repeat, neighbor]) {
    const next = capture({ ...page, getSelection: () => ({ focusNode }) }, origin, on);
    assert.equal(next.text, snapshot.text);
    assert.equal(sameSnapshot(snapshot, next), false);
  }
  const replaced = writing(first.data);
  replaced.parentElement = paragraph;
  paragraph.childNodes[0] = replaced;
  const latest = capture({ ...page, getSelection: () => ({ focusNode: replaced }) }, origin, on);
  assert.equal(sameSnapshot(snapshot, latest), false);
});

const gmail = "https://mail.google.com";
const slack = "https://app.slack.com";
const enabled = site => ({ ...on, allowedOrigins: [site] });

function gmailDraft(anchor, ...children) {
  const page = richPage(anchor, ...children);
  const field = page.activeElement;
  field.attributes = { role: "textbox", "aria-multiline": "true", g_editable: "true", "aria-label": "Message Body" };
  const compose = markup("DIV", { attributes: { role: "dialog", "data-draft-id": "draft-a" } }, field);
  return { page: { ...page, URL: gmail + "/mail/u/0/#inbox?compose=draft-a" }, compose };
}

test("Gmail requires a request for the active draft and skips signature and quoted-message text", () => {
  let reads = 0;
  const body = writing("😀 We was ready.");
  Object.defineProperty(body, "data", { get: () => { reads++; return "😀 We was ready."; } });
  const signature = unreadable();
  const quote = unreadable();
  const { page, compose } = gmailDraft(body, body,
    markup("DIV", { attributes: { "data-smartmail": "gmail_signature" } }, signature),
    markup("DIV", { classes: ["gmail_quote"] }, quote));
  const request = reviewScope(page, gmail, enabled(gmail));
  assert.equal(request?.host, "gmail");
  assert.equal(capture(page, gmail, enabled(gmail)), null);
  assert.equal(reads, 0);
  const snapshot = capture(page, gmail, enabled(gmail), request);
  assert.equal(snapshot.text, "😀 We was ready.");
  const range = nativeEditRange(page, snapshot, { start: 6, end: 9, replacements: ["were"] });
  assert.equal(range.startContainer, body);
  assert.deepEqual([range.startOffset, range.endOffset], [6, 9]);
  for (const focusNode of [signature, quote])
    assert.equal(capture({ ...page, getSelection: () => ({ focusNode }) }, gmail, enabled(gmail), request), null);
  assert.equal(reads, 1);

  compose.attributes["data-draft-id"] = "draft-b";
  assert.equal(capture(page, gmail, enabled(gmail), request), null);
  const newRequest = reviewScope(page, gmail, enabled(gmail));
  const confidential = markup("DIV", { attributes: { "data-confidential-mode": "true" } });
  confidential.parentElement = compose;
  compose.childNodes.push(confidential);
  assert.equal(reviewScope(page, gmail, enabled(gmail)), null);
  assert.equal(capture(page, gmail, enabled(gmail), newRequest), null);
  assert.equal(reads, 1);
});

test("Gmail keeps suggestions across formatting boundaries and inside links copy-only", () => {
  const plain = writing("😀 We w");
  const emphasis = writing("as ready. We was ready.");
  const linked = writing(" We was there.");
  const paragraph = markup("P", {}, plain, markup("STRONG", {}, emphasis), markup("A", {}, linked));
  const { page } = gmailDraft(emphasis, paragraph);
  const request = reviewScope(page, gmail, enabled(gmail));
  const snapshot = capture(page, gmail, enabled(gmail), request);
  const matches = [...snapshot.text.matchAll(/was/gu)].map(match => ({
    start: match.index, end: match.index + 3, replacements: ["were"],
  }));
  assert.equal(nativeEditRange(page, snapshot, matches[0]), null);
  assert.equal(nativeEditRange(page, snapshot, matches[1]).startContainer, emphasis);
  assert.equal(nativeEditRange(page, snapshot, matches[2]), null);
});

test("Gmail recipient, subject, settings and unrecognized editor controls never reach text access", () => {
  const field = input({});
  Object.defineProperty(field, "value", { get: () => assert.fail("Gmail surrounding field read") });
  const mailbox = gmail + "/mail/u/0/#inbox";
  assert.equal(capture({ ...doc(field), URL: mailbox }, gmail, enabled(gmail)), null);
  for (const label of ["Signature", "To", "Subject", null]) {
    const anchor = unreadable();
    const { page } = gmailDraft(anchor, anchor);
    page.activeElement.attributes["aria-label"] = label;
    assert.equal(reviewScope(page, gmail, enabled(gmail)), null);
  }
  const anchor = unreadable();
  const { page } = gmailDraft(anchor, anchor);
  assert.equal(reviewScope({ ...page, URL: gmail + "/mail/u/0/#settings/general" }, gmail, enabled(gmail)), null);
  assert.equal(reviewScope(page, gmail, { ...enabled(gmail), excludedOrigins: [gmail] }), null);
});

test("Slack checks the active message composer and separates text at mention and emoji controls", () => {
  const message = writing("The files is ready.");
  const mention = unreadable();
  const emoji = unreadable();
  const page = richPage(message, markup("P", {}, unreadable(),
    markup("SPAN", { attributes: { contenteditable: "false", "data-qa": "mention" } }, mention),
    message, markup("SPAN", { attributes: { "data-stringify-type": "emoji" } }, emoji), unreadable()));
  const field = page.activeElement;
  field.classes = ["ql-editor"];
  const composer = markup("DIV", { attributes: { "data-qa": "message_input", "data-channel-id": "channel-a" } }, field);
  page.URL = slack + "/client/team/channel-a";
  const snapshot = capture(page, slack, enabled(slack));
  assert.equal(snapshot.text, message.data);
  assert.equal(nativeEditRange(page, snapshot, { start: 10, end: 12, replacements: ["are"] }), null);
  for (const focusNode of [mention, emoji])
    assert.equal(capture({ ...page, getSelection: () => ({ focusNode }) }, slack, enabled(slack)), null);
  assert.equal(sameSnapshot(snapshot, capture({ ...page, URL: slack + "/client/team/channel-b" }, slack, enabled(slack))), false);
  composer.attributes["data-thread-ts"] = "thread-b";
  assert.equal(sameSnapshot(snapshot, capture(page, slack, enabled(slack))), false);

  Object.defineProperty(message, "data", { get: () => assert.fail("Slack text read outside the draft composer") });
  composer.attributes["data-qa"] = "message_editor";
  assert.equal(capture(page, slack, enabled(slack)), null);
  const search = input({});
  Object.defineProperty(search, "value", { get: () => assert.fail("Slack search read") });
  assert.equal(capture({ ...doc(search), URL: page.URL }, slack, enabled(slack)), null);
});

test("packaged local engine returns UTF-16 spans and revisions for repeated matches", async () => {
  const engine = await openChecker(await readFile(new URL("dist/chromium/writing_engine.wasm", import.meta.url)));
  const result = engine({ schemaVersion: 1, editorId: "browser", paragraphId: "focused", revision: 18,
    locale: "en-US", languageMode: "auto", text: "😀 We was ready. We was ready.", preferencesVersion: 1 });
  assert.equal(result.revision, 18);
  assert.deepEqual(result.suggestions.map(item => [item.start, item.end, item.original]), [[6, 9, "was"], [20, 23, "was"]]);
});

test("the packaged companion engine routes mixed text without changing the captured paragraph", async () => {
  const engine = await openChecker(await readFile(new URL("dist/chromium/writing_engine.wasm", import.meta.url)));
  const text = "😀 Ellos tambien llegarán. Nous somme prêts.";
  const result = engine({ schemaVersion: 1, editorId: "browser", paragraphId: "focused", revision: 19,
    locale: "en-US", languageMode: "auto", text, preferencesVersion: 1 });
  assert.equal(result.language, "mixed");
  assert.deepEqual(result.suggestions.map(item => [text.slice(item.start, item.end), item.replacements[0]]),
    [["tambien", "también"], ["somme", "sommes"]]);
});

const fixture = await readFile(new URL("../../fixtures/content-policy/task-42.json", import.meta.url), "utf8").then(JSON.parse);
const kinds = ["Email", "Phone", "PaymentCard", "UsSsn"];
const expectedMasked = fixture.values.reduce((text, value) => text.replace(value, "█".repeat(value.length)), fixture.text);

test("managed exact, nested and IDN exclusions override local opt-in before the companion reads the page", () => {
  const managed = managedPolicy({ excludedDomains: fixture.domains, redact: kinds });
  for (const url of fixture.allowed) {
    const site = getOrigin(url);
    assert.equal(allowed(site, { ...on, allowedOrigins: [site], managed }), true, url);
  }
  for (const url of fixture.excluded) {
    const site = getOrigin(url);
    const page = { ...doc(null), get activeElement() { return assert.fail("excluded document was accessed"); } };
    assert.equal(capture(page, site, { ...on, allowedOrigins: [site], managed }), null, url);
  }
  assert.equal(allowed(origin, { ...on, managed: managedPolicy({excludedDomains: ["http://bad/path"]}) }), false);
});

test("companion fails closed for a managed read error and preserves unmanaged Firefox behavior", async () => {
  const settings = message => readSettings({ storage: { local: { get: async () => on },
    managed: { get: async () => { throw new Error(message); } } } });
  assert.equal(allowed(origin, await settings("Failed to retrieve policy")), false);
  assert.equal(allowed(origin, await settings("Managed storage manifest not found")), true);
});

test("the packaged checker identifies adjacent ranges after masking, including UTF-16 after emoji", async () => {
  const redacted = redactText(fixture.text, kinds);
  assert.equal(redacted.text, expectedMasked);
  assert.equal(redacted.text.length, fixture.text.length);
  assert.equal(redacted.ranges.length, 4);
  const engine = await openChecker(await readFile(new URL("dist/chromium/writing_engine.wasm", import.meta.url)));
  const result = engine({ schemaVersion: 1, editorId: "browser", paragraphId: "focused", revision: 27,
    locale: "en-US", languageMode: "en", text: redacted.text, preferencesVersion: 1 });
  const span = redacted.ranges[0];
  const crossing = { start: span.start - 1, end: span.start + 1,
    original: fixture.text.slice(span.start - 1, span.start + 1), replacements: ["changed"] };
  const issues = safeSuggestions({ suggestions: [...result.suggestions, crossing] }, fixture.text, redacted.ranges);
  const edit = issues.findLast(item => item.original === "was");
  assert.equal(edit.start, fixture.text.lastIndexOf("was"));
  assert.ok(!issues.includes(crossing));
  const after = fixture.text.slice(0, edit.start) + edit.replacements[0] + fixture.text.slice(edit.end);
  assert.ok(after.endsWith("We were ready."));
  for (const value of fixture.values) assert.ok(after.includes(value));
});

const [policyScript, contentScript] = await Promise.all(["policy.js", "content.js"].map(file =>
  readFile(new URL(file, import.meta.url), "utf8")));

function reviewElement() {
  return {
    children: [], listeners: {}, dataset: {}, style: {},
    append(...children) { this.children.push(...children); },
    attachShadow() { this.shadow = reviewElement(); return this.shadow; },
    addEventListener(name, listener) { this.listeners[name] = listener; },
    setAttribute() {},
    remove() { this.removed = true; },
  };
}

function reviewControl(element, name) {
  if (element.textContent === name || element.dataset.testid === name) return element;
  for (const child of element.children) {
    const control = reviewControl(child, name);
    if (control) return control;
  }
}

async function openGmailReview(commandSucceeds = true) {
  const draftText = "😀 We was ready. We was ready.";
  const body = writing(draftText);
  let reads = 0;
  Object.defineProperty(body, "data", { get() { reads++; return draftText; } });
  const { page, compose } = gmailDraft(body, body,
    markup("DIV", { classes: ["gmail_signature"] }, unreadable()));
  page.activeElement.getBoundingClientRect = () => ({ top: 20, bottom: 60, left: 20, right: 260 });
  const selection = {
    anchorNode: body, anchorOffset: 3, focusNode: body, focusOffset: 3, rangeCount: 1,
    removeAllRanges() { this.rangeCount = 0; },
    addRange(range) {
      this.anchorNode = range.startContainer;
      this.anchorOffset = range.startOffset;
      this.focusNode = range.endContainer;
      this.focusOffset = range.endOffset;
      this.rangeCount = 1;
      this.onAddRange?.();
    },
    setBaseAndExtent(anchorNode, anchorOffset, focusNode, focusOffset) {
      Object.assign(this, { anchorNode, anchorOffset, focusNode, focusOffset });
    },
  };
  let root;
  let runScheduled;
  const listeners = {};
  const checks = [];
  const commands = [];
  const copied = [];
  runInNewContext(policyScript + "\n" + contentScript, {
    URL, location: { href: page.URL }, CSS: {}, innerWidth: 800, innerHeight: 600,
    document: {
      ...page, getSelection: () => selection, createElement: reviewElement,
      documentElement: { append(element) { root = element; } },
      addEventListener(name, listener) { listeners[name] = listener; },
      execCommand(name, showUI, text) {
        const { anchorNode, anchorOffset, focusNode, focusOffset } = selection;
        commands.push({ name, showUI, text, anchorNode, anchorOffset, focusNode, focusOffset });
        return commandSucceeds;
      },
    },
    window: { addEventListener() {} },
    navigator: { clipboard: { writeText: async text => { copied.push(text); } } },
    setTimeout: callback => { runScheduled = callback; }, clearTimeout() {},
    chrome: {
      storage: { local: { get: async () => enabled(gmail) }, managed: { get: async () => ({}) },
        onChanged: { addListener() {} } },
      runtime: { sendMessage: async message => {
        checks.push(message.text);
        return { revision: message.revision, suggestions: [...message.text.matchAll(/was/gu)].map(match => ({
          start: match.index, end: match.index + 3, original: match[0], replacements: ["were"],
        })) };
      } },
    },
  });
  await runScheduled();
  const checkDraft = reviewControl(root.shadow, "Check draft");
  checkDraft.listeners.click({ isTrusted: false });
  assert.deepEqual(checks, []);
  assert.equal(reads, 0);
  checkDraft.listeners.click({ isTrusted: true });
  await new Promise(resolve => setImmediate(resolve));
  assert.deepEqual(checks, [draftText]);
  function control(name) {
    const button = reviewControl(root.shadow, name);
    assert.ok(button, `expected ${name}`);
    return button;
  }
  control("TypeOn · 2").listeners.click();
  return { body, compose, root, selection, control, checks, commands, copied,
    selectionChanged: listeners.selectionchange, runScheduled: () => runScheduled(), get reads() { return reads; } };
}

test("Gmail Accept sends one native edit for the selected occurrence without requesting another check", async () => {
  const review = await openGmailReview();
  review.control("Next").listeners.click();
  const accept = review.control("typeon-accept-suggestion");
  assert.equal(accept.hidden, false);
  await Promise.all([accept.listeners.click(), accept.listeners.click()]);
  assert.deepEqual(review.commands, [{ name: "insertText", showUI: false, text: "were",
    anchorNode: review.body, anchorOffset: 20, focusNode: review.body, focusOffset: 23 }]);
  await review.runScheduled();
  assert.equal(review.checks.length, 1);
});

test("Gmail Accept revalidates an unchanged draft before and after setting the native selection", async () => {
  const protectedDraft = await openGmailReview();
  protectedDraft.compose.attributes["data-confidential-mode"] = "true";
  const readsBeforeEdit = protectedDraft.reads;
  await protectedDraft.control("typeon-accept-suggestion").listeners.click();
  assert.deepEqual(protectedDraft.commands, []);
  assert.equal(protectedDraft.reads, readsBeforeEdit);
  assert.equal(protectedDraft.root.removed, true);

  const replacedDraft = await openGmailReview();
  replacedDraft.selection.onAddRange = () => { replacedDraft.compose.attributes["data-draft-id"] = "draft-b"; };
  await replacedDraft.control("typeon-accept-suggestion").listeners.click();
  assert.deepEqual(replacedDraft.commands, []);
  assert.equal(replacedDraft.selection.anchorOffset, 6);
});

test("a rejected Gmail native edit restores the caret and leaves Copy usable", async () => {
  const review = await openGmailReview(false);
  const accept = review.control("typeon-accept-suggestion");
  await accept.listeners.click();
  assert.equal(review.commands.length, 1);
  assert.deepEqual([review.selection.anchorOffset, review.selection.focusOffset], [3, 3]);
  review.selectionChanged();
  assert.equal(review.root.removed, undefined);
  assert.equal(accept.hidden, true);
  await review.control("Copy suggestion").listeners.click();
  assert.deepEqual(review.copied, ["were"]);
  assert.equal(review.checks.length, 1);
});

test("a real caret move or new draft still invalidates a restored Gmail review", async () => {
  const moved = await openGmailReview(false);
  await moved.control("typeon-accept-suggestion").listeners.click();
  moved.selectionChanged();
  moved.selection.anchorOffset = moved.selection.focusOffset = 4;
  moved.selectionChanged();
  assert.equal(moved.root.removed, true);

  const switched = await openGmailReview(false);
  await switched.control("typeon-accept-suggestion").listeners.click();
  switched.compose.attributes["data-draft-id"] = "draft-b";
  switched.selectionChanged();
  assert.equal(switched.root.removed, true);
});

test("the content script sends only masked text and discards a reply when policy is revoked", async () => {
  let settings = { redact: kinds };
  let valueReads = 0;
  let pendingTimer;
  let policyChanged;
  let resolveReply;
  let presentCalls = 0;
  let sent;
  const queued = new Promise(resolve => { sent = resolve; });
  const field = input({ get value() { valueReads++; return fixture.text; } });
  // input() copies overrides into a plain object. Restore the audited value getter.
  Object.defineProperty(field, "value", { get: () => { valueReads++; return fixture.text; } });
  valueReads = 0;
  runInNewContext(policyScript + "\n" + contentScript, {
    URL, location: { href: origin }, CSS: {},
    document: { ...doc(field), addEventListener() {}, createElement() { presentCalls++; throw new Error("stale"); } },
    window: { addEventListener() {} },
    setTimeout: action => { pendingTimer = action; }, clearTimeout() {},
    chrome: {
      storage: { local: { get: async () => on }, managed: { get: async () => settings },
        onChanged: { addListener: callback => { policyChanged = callback; } } },
      runtime: { sendMessage: message => {
        sent(message);
        return new Promise(resolve => { resolveReply = resolve; });
      } },
    },
  });
  const checking = pendingTimer();
  const message = await queued;
  assert.equal(message.text, expectedMasked);
  assert.equal(valueReads, 1);
  settings = { excludedDomains: ["localhost"], redact: kinds };
  policyChanged({ excludedDomains: { newValue: ["localhost"] } }, "managed");
  resolveReply({ revision: message.revision, suggestions: [{ start: 6, end: 9, original: "was", replacements: ["were"] }] });
  await checking;
  await pendingTimer();
  assert.equal(presentCalls, 0);
  assert.equal(valueReads, 1);
});
