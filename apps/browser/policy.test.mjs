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
  assert.equal(managedPolicy({ redact: [["Email"]] }).blocked, true);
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

test("invalid origin lists cannot grant access by partial match or lose an exclusion", () => {
  for (const settings of [
    { ...on, allowedOrigins: origin + "0" },
    { ...on, allowedOrigins: [origin, null] },
    { ...on, excludedOrigins: "bad data" },
    { ...on, excludedOrigins: [42] },
  ]) {
    const page = { ...doc(null), get activeElement() { assert.fail("field accessed with invalid preferences"); } };
    assert.equal(capture(page, origin, settings), null);
  }
});

test("a trailing DNS dot cannot turn a protected composer into an ordinary field", () => {
  for (const site of [gmail + ".", slack + ".", "https://team.slack.com."]) {
    const field = input({});
    Object.defineProperty(field, "value", { get() { assert.fail("protected field was read"); } });
    assert.equal(capture({ ...doc(field), URL: site + "/mail/" }, site, enabled(site)), null);
  }
});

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

test("email masking skips long incomplete addresses and keeps adjacent Unicode masks at UTF-16 offsets", () => {
  const prefix = "😀 " + "x".repeat(3900) + "@not-a-domain ";
  const address = "a+b@example.org+two@example.org";
  const unicode = "𐐀é@bücher.test";
  const text = prefix + address + " " + unicode + " done";
  const start = prefix.length;
  const end = start + address.length;
  assert.deepEqual(redactText(text, ["Email"]), {
    text: prefix + "█".repeat(address.length) + " " + "█".repeat(unicode.length) + " done",
    ranges: [{ start, end }, { start: end + 1, end: end + 1 + unicode.length }],
  });
  assert.deepEqual(redactText("x".repeat(maxLength), ["Email"]).ranges, []);
});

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

test("the card discards unsafe alternatives without dropping valid removals or emoji", () => {
  const text = "😀 We was ready.";
  const valid = { start: 6, end: 9, original: "was",
    replacements: ["were", "line\nbreak", "a\u2028b", "\ud800", "x".repeat(maxLength + 1), "😀", "", "were"] };
  const partial = { ...valid, start: 0, end: 1, original: text[0] };
  const issues = safeSuggestions({ suggestions: [null, partial, valid] }, text, []);
  assert.deepEqual(issues.map(item => item.replacements), [["were", "😀", ""]]);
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
    attributes: {},
    setAttribute(name, value) { this.attributes[name] = value; },
    click() { return this.listeners.click(); },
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

function openGmailReview(commandSucceeds = true, replacements = ["were"], deletion = false, firstCheck = null) {
  return openReview({ commandSucceeds, replacements, deletion, firstCheck, gmailDraftMode: true });
}

async function openReview({ commandSucceeds = true, replacements = ["were", "had been"], deletion = false,
    firstCheck = null, gmailDraftMode = false, afterEdit = text => text, repeat = 2,
    clipboardWrite, ignoreCommand = false, highlights, categories = [], window = { addEventListener() {} },
    updatedChoices = replacements, textarea = false, access = () => true, readLocal = async () => gmailDraftMode ? enabled(gmail) : on } = {}) {
  let draftText = "😀 " + Array(repeat).fill("We was ready.").join(" ");
  const body = writing(draftText);
  let reads = 0;
  Object.defineProperty(body, "data", { get() { reads++; return draftText; } });
  const { page, compose } = gmailDraftMode ? gmailDraft(body, body,
    markup("DIV", { classes: ["gmail_signature"] }, unreadable())) : { page: { ...richPage(body, body), URL: origin } };
  if (textarea) page.activeElement = input({ tagName: "TEXTAREA", value: draftText + "\n" + draftText, selectionStart: 4 });
  if (deletion) page.queryCommandSupported = command => command === "delete" || command === "insertText";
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
    URL, location: { href: page.URL }, CSS: { highlights }, Highlight: class extends Set {
      constructor(...ranges) { super(ranges); }
    }, innerWidth: 800, innerHeight: 600,
    document: {
      ...page, getSelection: () => selection, createElement: reviewElement,
      documentElement: { append(element) { root = element; } },
      addEventListener(name, listener) { listeners[name] = listener; },
      execCommand(name, showUI, text) {
        const { anchorNode, anchorOffset, focusNode, focusOffset } = selection;
        commands.push({ name, showUI, text, anchorNode, anchorOffset, focusNode, focusOffset });
        if (commandSucceeds && !ignoreCommand) {
          draftText = afterEdit(draftText.slice(0, anchorOffset) + (text ?? "") + draftText.slice(focusOffset));
          body.length = draftText.length;
          listeners.input({ isComposing: false, target: page.activeElement });
        }
        return commandSucceeds;
      },
    },
    window,
    navigator: { clipboard: { writeText: clipboardWrite ?? (async text => { copied.push(text); }) } },
    setTimeout: callback => { runScheduled = callback; }, clearTimeout() {},
    chrome: {
      storage: { local: { get: readLocal }, managed: { get: async () => ({}) },
        onChanged: { addListener() {} } },
      runtime: { onMessage: { addListener() {} }, sendMessage: async message => {
        if (message.type === "typeon-access") return access(message);
        checks.push(message.text);
        if (firstCheck && checks.length === 1) return firstCheck(message);
        return { revision: message.revision, suggestions: [...message.text.matchAll(/was/gu)].map((match, index) => ({
          category: categories[index],
          start: match.index, end: match.index + 3, original: match[0], ruleId: "agreement",
          replacements: checks.length === 1 ? replacements : updatedChoices,
        })) };
      } },
    },
  });
  await runScheduled();
  if (gmailDraftMode) {
    const checkDraft = reviewControl(root.shadow, "Check draft");
    checkDraft.listeners.click({ isTrusted: false });
    assert.deepEqual(checks, []);
    assert.equal(reads, 0);
    checkDraft.listeners.click({ isTrusted: true });
    await new Promise(resolve => setImmediate(resolve));
  }
  assert.deepEqual(checks, [draftText]);
  function control(name) {
    const button = reviewControl(root.shadow, name);
    assert.ok(button, `expected ${name}`);
    return button;
  }
  if (!firstCheck) control("TypeOn · " + repeat).listeners.click();
  return { body, field: page.activeElement, compose, get root() { return root; }, selection, control, checks, commands, copied, keydown: listeners.keydown,
    selectionChanged: listeners.selectionchange, input: () => listeners.input({ isComposing: false }),
    runScheduled: () => runScheduled(), get reads() { return reads; } };
}

test("placement avoids short fields, coalesces scroll and resize, and cancels retired frames", async () => {
  const frames = new Set();
  const window = {
    addEventListener(name, listener) { this[name] = listener; },
    requestAnimationFrame(callback) { frames.add(callback); return callback; },
    cancelAnimationFrame(callback) { frames.delete(callback); },
  };
  const review = await openReview({ window });
  assert.equal(review.root.style.top, "66px");
  let reads = 0;
  review.root.offsetHeight = 200;
  review.field.getBoundingClientRect = () => {
    reads++;
    return { top: 510, bottom: 550, left: 20, right: 260 };
  };
  window.scroll();
  window.scroll();
  window.resize();
  assert.equal(frames.size, 1);
  assert.equal(reads, 0);
  const [place] = frames;
  frames.delete(place);
  place();
  assert.equal(reads, 1);
  assert.equal(review.root.style.top, "304px");
  window.scroll();
  review.input();
  assert.equal(frames.size, 0);
});

test("the primary action follows the available edit, copy and recovery paths", async () => {
  const review = await openReview({ repeat: 1, commandSucceeds: false });
  assert.equal(review.control("typeon-accept-suggestion").className, "primary");
  assert.equal(review.control("TypeOn · 1").attributes["aria-label"], "Review 1 TypeOn suggestion");
  await review.control("typeon-accept-suggestion").click();
  assert.equal(review.control("Copy suggestion").className, "primary");
  review.control("Dismiss").click();
  assert.equal(review.control("Undo dismiss").className, "primary");
});

test("a stalled clipboard does not lock the review or confirm a later suggestion", async () => {
  let finish;
  const review = await openReview({ clipboardWrite: () => new Promise(resolve => { finish = resolve; }) });
  const pending = review.control("Copy suggestion").click();
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(review.control("Next").disabled, true);
  review.runScheduled();
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(review.control("Next").disabled, false);
  await pending;
  review.control("Clipboard unavailable.");
  review.control("Next").click();
  finish();
  await new Promise(resolve => setImmediate(resolve));
  review.control("Suggestion 2 of 2");
  assert.equal(reviewControl(review.root.shadow, "Suggestion copied."), undefined);
});

test("a stalled preferences read retires the review without applying a delayed edit", async () => {
  let finish;
  let stall = false;
  const review = await openReview({ readLocal: () => stall ? new Promise(resolve => { finish = resolve; }) : on });
  stall = true;
  const pending = review.control("typeon-accept-suggestion").click();
  review.runScheduled();
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(review.root.removed, true);
  finish(on);
  await pending;
  assert.deepEqual(review.commands, []);
});

test("an ordinary rich editor keeps a dismissal and its wording after an earlier edit shifts it", async () => {
  const review = await openReview();
  review.control("Next").click();
  review.control("Option 1 of 2 · Next").click();
  review.control("Dismiss").click();
  const oldUndo = review.control("Undo dismiss");
  await review.control("typeon-accept-suggestion").click();
  review.selectionChanged();
  await review.runScheduled();
  assert.equal(review.checks.length, 2);
  oldUndo.click();
  assert.equal(review.control("Undo dismiss").hidden, false);
  review.control("All suggestions dismissed.");
  review.control("Undo dismiss").click();
  review.control("Option 2 of 2 · Next");
  await review.control("typeon-accept-suggestion").click();
  assert.equal(review.commands[1].anchorOffset, 21);
  assert.equal(review.commands[1].text, "had been");
});

test("ordinary rich text keeps a chosen alternative when the caret moves or a later edit is applied", async () => {
  const review = await openReview();
  review.control("Option 1 of 2 · Next").click();
  review.selection.focusOffset = 7;
  review.selectionChanged();
  assert.ok(!review.root.removed);
  review.control("Next").click();
  await review.control("typeon-accept-suggestion").click();
  await review.runScheduled();
  await review.control("Copy suggestion").click();
  assert.deepEqual(review.copied, ["had been"]);
});

test("an unexpected host edit starts a fresh review even if another occurrence still matches", async () => {
  const review = await openReview({ afterEdit: text => text + " More." });
  review.control("Dismiss").click();
  await review.control("typeon-accept-suggestion").click();
  await review.runScheduled();
  assert.equal(review.control("Undo dismiss").hidden, true);
  assert.equal(review.control("TypeOn · 1").attributes["aria-expanded"], "false");
});

test("deleting a repeated occurrence preserves both dismissals in reverse order at their new offsets", async () => {
  const review = await openReview({ replacements: ["", "were"], deletion: true, repeat: 3 });
  review.control("Next").click();
  review.control("Next").click();
  review.control("Option 1 of 2 · Next").click();
  review.control("Dismiss").click();
  review.control("Dismiss").click();
  await review.control("typeon-accept-suggestion").click();
  await review.runScheduled();
  review.control("All suggestions dismissed.");
  review.control("Undo dismiss").click();
  review.control("Option 1 of 2 · Next");
  review.control("Undo dismiss").click();
  review.control("Suggestion 2 of 2");
  await review.control("typeon-accept-suggestion").click();
  assert.equal(review.commands[0].name, "delete");
  assert.equal(review.commands[1].anchorOffset, 31);
  assert.equal(review.commands[1].text, "were");
});

test("new wording for a previously dismissed issue is visible after an edit", async () => {
  const review = await openReview({ updatedChoices: ["are"] });
  review.control("Dismiss").click();
  await review.control("typeon-accept-suggestion").click();
  await review.runScheduled();
  assert.equal(review.control("Undo dismiss").hidden, true);
  await review.control("Copy suggestion").click();
  assert.deepEqual(review.copied, ["are"]);
});

test("a new input event cancels pending decisions even if the final text is identical", async () => {
  const review = await openReview();
  review.control("Dismiss").click();
  await review.control("typeon-accept-suggestion").click();
  review.input();
  await review.runScheduled();
  assert.equal(review.control("Undo dismiss").hidden, true);
  assert.equal(review.control("TypeOn · 1").attributes["aria-expanded"], "false");
});

test("a reordered replacement list preserves wording rather than its previous index", async () => {
  const review = await openReview({ updatedChoices: ["had been", "were"] });
  review.control("Option 1 of 2 · Next").click();
  review.control("Next").click();
  await review.control("typeon-accept-suggestion").click();
  await review.runScheduled();
  await review.control("Copy suggestion").click();
  assert.deepEqual(review.copied, ["had been"]);
});

test("undo recovers the dismissed default even after the checker reranks it", async () => {
  const review = await openReview({ updatedChoices: ["had been", "were"] });
  review.control("Dismiss").click();
  await review.control("typeon-accept-suggestion").click();
  await review.runScheduled();
  review.control("Undo dismiss").click();
  await review.control("Copy suggestion").click();
  assert.deepEqual(review.copied, ["were"]);
});

test("restore all keeps the last dismissed occurrence selected, in original order", async () => {
  const review = await openReview({ repeat: 3 });
  review.control("Dismiss").click();
  assert.equal(review.control("Restore all").hidden, true);
  review.control("Next").click();
  review.control("Option 1 of 2 · Next").click();
  review.control("Dismiss").click();
  assert.equal(review.control("Restore all").hidden, false);
  review.keydown({ code: "KeyA", isTrusted: true, altKey: true, shiftKey: true,
    preventDefault() {}, stopPropagation() {} });
  review.control("Suggestion 3 of 3");
  review.control("was → had been");
  assert.equal(review.control("Restore all").hidden, true);
  assert.equal(review.control("Undo dismiss").hidden, true);
  await review.control("typeon-accept-suggestion").click();
  assert.equal(review.commands[0].anchorOffset, 34);
  assert.equal(review.commands[0].text, "had been");
});

test("rich-text caret checks retire a revoked card without reading the text again", async () => {
  let permitted = true;
  const review = await openReview({ access: () => permitted });
  review.control("Dismiss").click();
  review.selectionChanged();
  await review.runScheduled();
  review.control("Undo dismiss").click();
  review.control("Suggestion 1 of 2");
  const before = review.reads;
  permitted = false;
  review.selectionChanged();
  await review.runScheduled();
  assert.equal(review.root.removed, true);
  assert.equal(review.reads, before);
  assert.equal(review.checks.length, 1);
});

test("textarea caret moves preserve choices only on the same unchanged line", async () => {
  const review = await openReview({ textarea: true });
  review.control("Option 1 of 2 · Next").click();
  review.control("Dismiss").click();
  review.field.selectionStart = 12;
  review.selectionChanged();
  await review.runScheduled();
  assert.equal(review.checks.length, 1);
  review.control("Undo dismiss").click();
  review.control("Option 2 of 2 · Next");
  review.field.selectionStart = review.field.value.length;
  review.selectionChanged();
  await review.runScheduled();
  assert.equal(review.checks.length, 2);
  assert.equal(review.control("Undo dismiss").hidden, true);
  review.control("Option 1 of 2 · Next");
});

test("a programmatic textarea edit without an input event clears decisions on selection change", async () => {
  const review = await openReview({ textarea: true });
  review.control("Dismiss").click();
  review.field.value = review.field.value.replace("ready", "early");
  review.selectionChanged();
  await review.runScheduled();
  assert.equal(review.root.removed, true);
  await review.runScheduled();
  assert.equal(review.checks.length, 2);
  assert.match(review.checks[1], /early/);
  assert.equal(review.control("Undo dismiss").hidden, true);
});

test("host permission loss blocks re-reading, copying and applying even with stale settings", async () => {
  for (const action of ["Copy suggestion", "Accept", "caret", "input"]) {
    let permitted = true;
    const review = await openReview({ textarea: action === "caret", access(message) {
      assert.deepEqual(Object.keys(message).sort(), ["policyKey", "type"]);
      return permitted;
    } });
    permitted = false;
    const before = review.reads;
    let valueReads = 0;
    if (action === "caret") {
      Object.defineProperty(review.field, "value", { get() { valueReads++; return "private"; } });
      review.selectionChanged();
      await review.runScheduled();
    } else if (action === "input") {
      review.input();
      await review.runScheduled();
    } else {
      review.control(action).click();
      await new Promise(resolve => setImmediate(resolve));
    }
    assert.equal(review.root.removed, true, action);
    assert.equal(review.reads, before, action);
    assert.equal(valueReads, 0);
    assert.equal(review.checks.length, 1);
    assert.deepEqual(review.commands, []);
    assert.deepEqual(review.copied, []);
  }
});

test("a revoked site cannot reread a textarea while validating a caret move", async () => {
  let settings = on;
  const review = await openReview({ textarea: true, readLocal: async () => settings });
  settings = { ...on, allowedOrigins: [] };
  let reads = 0;
  Object.defineProperty(review.field, "value", { get() { reads++; return "private"; } });
  review.selectionChanged();
  await review.runScheduled();
  assert.equal(review.root.removed, true);
  await review.runScheduled();
  assert.equal(reads, 0);
  assert.equal(review.checks.length, 1);
});

test("Gmail restores the manual check after a missing, rejected or mismatched reply", async () => {
  for (const firstCheck of [() => null, () => Promise.reject(new Error("offline")),
    ({ revision }) => ({ revision }), ({ revision }) => ({ revision: revision - 1, suggestions: [] })]) {
    const review = await openGmailReview(true, ["were"], false, firstCheck);
    review.control("TypeOn couldn’t check this line. Choose Check draft to retry.");
    assert.equal(review.reads, 1);
    assert.equal(review.checks.length, 1);
    review.control("Check draft").listeners.click({ isTrusted: true });
    await new Promise(resolve => setImmediate(resolve));
    review.control("TypeOn · 2");
    assert.equal(review.checks.length, 2);
  }
});

test("a late Gmail reply cannot overwrite a successful retry", async () => {
  let finish;
  const review = await openGmailReview(true, ["were"], false, ({ revision }) =>
    new Promise(resolve => { finish = () => resolve({ revision, suggestions: [] }); }));
  const progress = review.control("Checking draft…");
  assert.equal(progress.disabled, true);
  progress.listeners.click({ isTrusted: true });
  assert.equal(review.checks.length, 1);
  await review.runScheduled();
  await new Promise(resolve => setImmediate(resolve));
  review.control("Check draft").listeners.click({ isTrusted: true });
  await new Promise(resolve => setImmediate(resolve));
  const current = review.root;
  finish();
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(review.root, current);
  review.control("TypeOn · 2");
  assert.equal(review.checks.length, 2);
});

test("Gmail never restores a failed review into a different draft", async () => {
  let finish;
  const review = await openGmailReview(true, ["were"], false, () =>
    new Promise(resolve => { finish = resolve; }));
  const progress = review.root;
  review.compose.attributes["data-draft-id"] = "draft-b";
  finish(null);
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(progress.removed, true);
  assert.equal(review.root, progress);
  assert.equal(review.reads, 1);
  assert.equal(review.checks.length, 1);
});

for (const enter of ["Enter", "NumpadEnter"]) {
  test(`Keyboard review with ${enter} requires a trusted current editor and respects IME`, async () => {
    const review = await openGmailReview();
    function key(code, extra = {}) {
      let handled = false;
      review.keydown({ code, key: code, altKey: true, shiftKey: true, isTrusted: true,
        preventDefault() { handled = true; }, stopPropagation() {}, ...extra });
      return handled;
    }
    assert.equal(key(enter, { isTrusted: false }), false);
    assert.equal(key(enter, { isComposing: true }), false);
    assert.equal(key(enter, { altKey: false }), false);
    assert.equal(key("ArrowRight"), true);
    assert.equal(key("KeyD"), true);
    assert.equal(key("KeyU"), true);
    assert.equal(key("Escape", { shiftKey: false, altKey: false }), true);
    assert.equal(key(enter), false);
    assert.equal(key("KeyR"), true);
    assert.equal(key(enter), true);
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(review.commands.length, 1);
    assert.equal(review.commands[0].anchorOffset, 20);
    review.selectionChanged();
    assert.equal(key(enter), false);
  });
}

test("a retired card cannot dismiss, restore, copy or edit in a later Gmail review", async () => {
  const review = await openGmailReview(true, ["were", "had been"]);
  const old = ["Dismiss", "Undo dismiss", "Copy suggestion", "typeon-accept-suggestion", "Next"]
    .map(label => review.control(label));
  old[0].click();
  review.selectionChanged();
  await review.runScheduled();
  review.control("Check draft").listeners.click({ isTrusted: true });
  await new Promise(resolve => setImmediate(resolve));
  review.control("TypeOn · 2").click();
  for (const control of old) await control.click();
  assert.equal(review.commands.length, 0);
  assert.deepEqual(review.copied, []);
  review.control("Suggestion 1 of 2");
  assert.equal(review.control("Undo dismiss").hidden, true);
  await review.control("typeon-accept-suggestion").click();
  assert.equal(review.commands[0].anchorOffset, 6);
});

test("copy keeps the active review, wording and undo history until the editor changes", async () => {
  const review = await openGmailReview(false, ["were", "had been"]);
  review.control("Dismiss").click();
  review.control("Option 1 of 2 · Next").click();
  await review.control("Copy suggestion").click();
  assert.deepEqual(review.copied, ["had been"]);
  assert.equal(review.root.removed, undefined);
  review.control("Suggestion copied.");
  review.control("Undo dismiss").click();
  review.control("Next").click();
  review.control("was → had been");
  assert.equal(review.checks.length, 1);
  review.selectionChanged();
  assert.equal(review.root.removed, true);
});

test("Companion dismissals undo in place and keep the selected occurrence", async () => {
  const review = await openGmailReview();
  review.control("Next").listeners.click();
  review.control("Dismiss").listeners.click();
  review.control("Dismiss").listeners.click();
  assert.equal(review.control("typeon-accept-suggestion").hidden, true);
  review.control("Undo dismiss").listeners.click();
  review.control("Undo dismiss").listeners.click();
  await review.control("typeon-accept-suggestion").listeners.click();
  assert.equal(review.commands[0].anchorOffset, 20);
  assert.equal(review.checks.length, 1);
});

test("Companion applies a chosen alternative and resets it for the next issue", async () => {
  const review = await openGmailReview(true, ["were", "\u2588", null, "had been"]);
  review.control("Option 1 of 2 · Next").listeners.click();
  review.control("Next").listeners.click();
  review.control("Option 1 of 2 · Next").listeners.click();
  await review.control("typeon-accept-suggestion").listeners.click();
  assert.equal(review.commands[0].text, "had been");
  assert.equal(review.commands[0].anchorOffset, 20);
});

test("category marks and announcements follow dismissal, restore and draft invalidation", async () => {
  const highlights = new Map([["page-owned", true]]);
  const categories = ["grammar", "spelling", "clarity", "fluency", "punctuation"];
  const review = await openReview({ highlights, categories, repeat: categories.length });
  const starts = name => [...highlights.get("typeon-" + name)].map(range => range.startOffset);
  assert.deepEqual(starts("grammar"), [6, 62]);
  assert.deepEqual(starts("spelling"), [20]);
  assert.deepEqual(starts("clarity"), [34, 48]);
  review.control("Suggestion 1 of 5 · Grammar");
  review.control("Next").click();
  review.control("Suggestion 2 of 5 · Spelling");
  review.control("Dismiss").click();
  assert.equal(highlights.has("typeon-spelling"), false);
  const announcement = review.root.shadow.children.find(node => node.attributes["aria-atomic"] === "true");
  assert.match(announcement.textContent, /Suggestion 2 of 4 · Clarity/);
  review.control("Undo dismiss").click();
  assert.deepEqual(starts("spelling"), [20]);
  review.input();
  assert.deepEqual([...highlights.keys()], ["page-owned"]);
});

test("Review announces the selected wording and only offers available shortcuts", async () => {
  const review = await openGmailReview(false, ["were", "had been"]);
  const option = review.control("Option 1 of 2 · Next");
  assert.equal(option.attributes["aria-keyshortcuts"], "Alt+Shift+O");
  option.click();
  const announcement = review.root.shadow.children.find(node => node.attributes["aria-atomic"] === "true");
  assert.equal(announcement.textContent, 'Suggestion 1 of 2. Replace "was" with "had been". Option 2 of 2');
  await review.control("typeon-accept-suggestion").click();
  const card = review.root.shadow.children.find(node => node.attributes["aria-label"] === "TypeOn suggestion");
  const hint = card.children.find(node => node.textContent?.includes("Esc closes"));
  assert.match(hint.textContent, /C copy/);
  assert.doesNotMatch(hint.textContent, /Enter accept/);
  review.control("Dismiss").click();
  review.control("Dismiss").click();
  assert.equal(announcement.textContent, "All suggestions dismissed.");
  assert.equal(hint.textContent, "Alt + Shift with U restore, A restore all. Esc closes.");
});

test("Companion remembers each occurrence's alternative after navigation and dismissal", async () => {
  const review = await openGmailReview(true, ["were", "had been"]);
  review.control("Option 1 of 2 · Next").listeners.click();
  review.control("Next").listeners.click();
  assert.equal(review.control("Option 1 of 2 · Next").hidden, false);
  review.control("Previous").listeners.click();
  assert.equal(review.control("Option 2 of 2 · Next").hidden, false);
  review.control("Dismiss").listeners.click();
  review.control("Undo dismiss").listeners.click();
  await review.control("typeon-accept-suggestion").listeners.click();
  assert.equal(review.commands.length, 1);
  assert.equal(review.commands[0].text, "had been");
  assert.equal(review.commands[0].anchorOffset, 6);
});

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

test("An explicit removal only deletes the checked range and never copies an empty value", async () => {
  const review = await openGmailReview(true, ["were", "", "were", "was", null], true);
  review.control("Next").click();
  review.control("Option 1 of 2 · Next").click();
  const accept = review.control("typeon-accept-suggestion");
  assert.equal(accept.attributes["aria-label"], 'Accept removal of "was"');
  assert.equal(accept.hidden, false);
  assert.equal(review.control("Copy suggestion").hidden, true);
  await accept.click();
  assert.equal(review.commands.length, 1);
  const [cmd] = review.commands;
  assert.deepEqual([cmd.name, cmd.anchorOffset, cmd.focusOffset], ["delete", 20, 23]);
  assert.deepEqual(review.copied, []);
});

test("Unsupported or declined removals keep the caret and give manual instructions", async () => {
  const unsupported = await openGmailReview(true, [""]);
  assert.equal(unsupported.control("typeon-accept-suggestion").hidden, true);
  unsupported.control("Remove this text manually in your editor.");
  assert.deepEqual(unsupported.commands, []);
  const rejected = await openGmailReview(false, [""], true);
  await rejected.control("typeon-accept-suggestion").click();
  assert.deepEqual([rejected.selection.anchorOffset, rejected.selection.focusOffset], [3, 3]);
  rejected.control("Remove this text manually in your editor.");
  assert.equal(rejected.control("Copy suggestion").hidden, true);
});

test("No browser edit runs on an unexpectedly collapsed range", async () => {
  const review = await openGmailReview(true, [""], true);
  review.selection.isCollapsed = true;
  await review.control("typeon-accept-suggestion").click();
  assert.deepEqual(review.commands, []);
  assert.deepEqual([review.selection.anchorOffset, review.selection.focusOffset], [3, 3]);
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

test("a rejected edit only disables Accept for the current review", async () => {
  const review = await openReview({ commandSucceeds: false });
  await review.control("typeon-accept-suggestion").click();
  assert.equal(review.control("typeon-accept-suggestion").hidden, true);
  review.input();
  await review.runScheduled();
  review.control("TypeOn · 2").click();
  assert.equal(review.control("typeon-accept-suggestion").hidden, false);
});

test("a successful command with unchanged text restores selection and offers Copy", async () => {
  for (const options of [{ ignoreCommand: true }, { gmailDraftMode: true, ignoreCommand: true },
    { afterEdit: text => text.replace("were", "was") }]) {
    const review = await openReview(options);
    review.selection.anchorOffset = 5;
    await review.control("typeon-accept-suggestion").click();
    assert.deepEqual([review.selection.anchorOffset, review.selection.focusOffset], [5, 3]);
    assert.equal(review.control("typeon-accept-suggestion").hidden, true);
    await review.control("Copy suggestion").click();
    assert.deepEqual(review.copied, ["were"]);
    assert.equal(review.commands.length, 1);
    assert.equal(review.checks.length, 1);
  }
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

test("an unavailable or stale host grant prevents the first read or the post-analysis reread", async () => {
  for (const mode of ["denied", "unavailable", "malformed", "revoked after analysis"]) {
    let reads = 0;
    let scheduled;
    const messages = [];
    const field = input({});
    Object.defineProperty(field, "value", { get() { reads++; return "We was ready."; } });
    runInNewContext(policyScript + "\n" + contentScript, {
      URL, location: { href: origin }, CSS: {},
      document: { ...doc(field), addEventListener() {} },
      window: { addEventListener() {} },
      setTimeout: callback => { scheduled = callback; }, clearTimeout() {},
      chrome: {
        storage: { local: { get: async () => on }, managed: { get: async () => ({}) },
          onChanged: { addListener() {} } },
        runtime: { onMessage: { addListener() {} }, sendMessage: async message => {
          messages.push(message);
          if (message.type === "typeon-check") return { revision: message.revision, suggestions: [] };
          if (mode === "unavailable") throw new Error("background unavailable");
          if (mode === "malformed") return { allowed: true };
          return mode === "revoked after analysis" && messages.length === 1;
        } },
      },
    });
    await scheduled();
    const initialGrant = mode === "revoked after analysis";
    assert.equal(reads, initialGrant ? 1 : 0, mode);
    assert.deepEqual(messages.map(m => m.type), initialGrant
      ? ["typeon-access", "typeon-check", "typeon-access"] : ["typeon-access"], mode);
    assert.ok(messages.every(m => m.type === "typeon-check" || !("text" in m)));
  }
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
      runtime: { onMessage: { addListener() {} }, sendMessage: message => {
        if (message.type === "typeon-access") return true;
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
