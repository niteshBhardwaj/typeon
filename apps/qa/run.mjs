const select = id => document.getElementById(id);
const start = select("start");
const editor = select("editor");
let receive;
const requests = [];
globalThis.browser = {
  storage: { local: { get: async () => ({ desktopExcluded: true, allowedOrigins: [location.origin] }) },
    managed: { get: async () => ({}) }, onChanged: { addListener() {} } },
  permissions: { contains: async () => true, onRemoved: { addListener() {} } },
  runtime: {
    getURL: file => "/browser/" + file,
    onMessage: { addListener(listener) { receive = listener; } },
    sendMessage(message) {
      requests.push(message);
      return new Promise(resolve => receive(message, { tab: {}, frameId: 0, url: location.href }, resolve));
    },
  },
};
// Test-only handle to the closed review surface in this isolated fixture.
const attach = HTMLElement.prototype.attachShadow;
let shadow;
HTMLElement.prototype.attachShadow = function (options) {
  const result = attach.call(this, options);
  if (this.hasAttribute("data-typeon-companion")) {
    shadow = result;
    // The automated fixture also uses the real keyboard shortcuts, which
    // reject synthetic key events. Keep this handle confined to the QA page.
    if (location.hash === "#keyboard") globalThis.reviewFixture = result;
  }
  return result;
};
await import("/browser/background.mjs");
// The page and worker have separate message listeners in a real extension.
browser.runtime.onMessage = { addListener() {} };
await import("/browser/content.js");

function report(text) {
  const line = document.createElement("li");
  line.textContent = text;
  select("log").append(line);
}
function assert(value, label) {
  if (!value) throw new Error(label);
}
async function until(predicate, label) {
  for (let i = 0; i < 120; i++) {
    if (predicate()) return;
    await new Promise(resolve => setTimeout(resolve, 50));
  }
  throw new Error(label);
}
const findButton = (node, name) => [...node.querySelectorAll("button")]
  .find(button => button.textContent === name && !button.hidden && !button.disabled);

async function checkPanes() {
  const docs = select("docs").contentDocument;
  const word = select("word").contentDocument;
  let selection = { status: "ready", text: "We was ready.", review: { key: "fixture" } };
  let focusReturns = 0;
  const prepared = [];
  const selected = [];
  select("docs").contentWindow.google = { script: { host: { editor: { focus() { focusReturns++; } } }, run: {
    withSuccessHandler(resolve) {
      return { withFailureHandler: () => ({
        readTypeOnSelection: () => resolve(selection),
        prepareTypeOnCorrection(...args) {
          prepared.push(args);
          resolve({ status: prepared.length === 1 ? "formatting" : "stale" });
        },
        selectTypeOnCorrection(...args) {
          selected.push(args);
          resolve({ status: "selected", key: "selected-word" });
        },
      }) };
    },
  } } };
  for (const [pane, id, name] of [[docs, "check", "Docs"], [word, "review", "Word"]]) {
    const review = pane.getElementById(id);
    const status = pane.getElementById("status");
    await until(() => !review.disabled, name + " failed to load");
    if (name === "Word") {
      const office = pane.defaultView.Office;
      const notice = pane.getElementById("web-review-access");
      office.context.document.mode = office.DocumentMode.ReadOnly;
      review.focus();
      review.click();
      await until(() => !notice.hidden && findButton(pane, "Go to text"), "Word viewing mode unavailable");
      assert(!findButton(pane, "Accept"), "Word allowed edits in viewing mode");
      assert(findButton(pane, "Dismiss"), "Word disabled dismissal in viewing mode");
      office.context.document.mode = office.DocumentMode.ReadWrite;
    }
    review.focus();
    review.click();
    await until(() => findButton(pane, "Dismiss"), name + " suggestions unavailable");
    if (name === "Word") await until(() => findButton(pane, "Accept"), "Word did not restore editing");
    assert(status.getAttribute("role") === "status", name + " status role");
    assert(pane.body.textContent.includes("were"), name + " replacement");
    const html = pane.documentElement;
    const base = parseFloat(pane.defaultView.getComputedStyle(html).fontSize);
    const original = html.style.fontSize;
    try {
      for (const size of [300, 240]) {
        pane.defaultView.frameElement.style.width = size + "px";
        for (const scale of [1, 1.5, 2]) {
          html.style.fontSize = (base * scale) + "px";
          const context = name + " at " + size + " px and " + scale * 100 + "% text";
          assert(html.scrollWidth <= html.clientWidth + 1, context + " has horizontal overflow");
          for (const button of pane.querySelectorAll("button")) {
            // A closed details element can retain layout boxes for its hidden form.
            if (!button.getClientRects().length || button.closest("details:not([open])") ||
                button.checkVisibility?.({ visibilityProperty: true }) === false) continue;
            assert(button.innerText.trim() || button.getAttribute("aria-label"), context + " unlabeled button");
            assert(button.scrollWidth <= button.clientWidth + 1, context + " clipped button");
          }
        }
      }
    } finally {
      html.style.fontSize = original;
    }
    findButton(pane, "Dismiss").focus();
    findButton(pane, "Dismiss").click();
    await until(() => !findButton(pane, "Dismiss"), name + " dismissal");
    if (name === "Word") {
      const undo = pane.getElementById("undo-dismiss");
      await until(() => pane.activeElement === undo && !undo.hidden && !undo.disabled, "Word dismissal focus");
      undo.click();
      await until(() => findButton(pane, "Dismiss") && undo.hidden, "Word dismissal restored");
      await until(() => pane.activeElement === findButton(pane, "Accept"), "Word restored suggestion focus");
      await checkWordImprove(pane, html, base);
    } else {
      const undo = pane.getElementById("restore");
      await until(() => pane.activeElement === undo && !undo.hidden && !undo.disabled, "Docs dismissal focus");
      undo.click();
      await until(() => findButton(pane, "Dismiss") && undo.hidden, "Docs dismissal restored");
      await until(() => pane.activeElement === findButton(pane, "Prepare edit"), "Docs restored suggestion focus");
    }
    report("PASS " + name + " loaded, checked, fit 300 and 240 px at 100–200% text, and restored dismissal focus");
  }
  const docsStatus = docs.getElementById("status");
  findButton(docs, "Prepare edit").click();
  await until(() => docsStatus.textContent.includes("formatting boundary"), "Docs formatting guard");
  assert(JSON.stringify(prepared[0]) === JSON.stringify([selection.review, "fixture", 3, 6, "were"]),
    "Docs prepared the wrong target");
  findButton(docs, "Go to text").click();
  await until(() => focusReturns === 1, "Docs did not return focus to the document");
  assert(JSON.stringify(selected[0]) === JSON.stringify([selection.review, "fixture", 3, 6]),
    "Docs navigated to the wrong target");
  findButton(docs, "Prepare edit").click();
  await until(() => docsStatus.textContent.includes("selected text changed"), "Docs stale selection guard");
  assert(prepared[1][1] === "selected-word" && !findButton(docs, "Prepare edit") && focusReturns === 1,
    "Docs reused a stale selection or returned focus for a rejected edit");
  selection = { status: "empty" };
  docs.getElementById("check").click();
  await until(() => docs.getElementById("status").textContent.includes("Select some text"), "Docs empty state");
  report("PASS Docs keyboard focus, formatting, exact navigation, stale and empty selection");
}

async function checkWordImprove(pane, html, base) {
  const host = pane.defaultView.Word;
  const sample = "We was ready. Use teh box in order to go.";
  host.lines[0] = sample;
  host.selection = { index: 0, start: sample.indexOf("Use"), end: sample.length };
  const control = id => pane.getElementById(id);
  const improve = control("improve");
  const apply = control("apply-passage");
  const preview = control("suggested");
  improve.focus();
  improve.click();
  await until(() => !apply.disabled && preview.textContent === "Use the box to go.", "Word selection preview");
  assert(pane.activeElement === control("passage-title"), "Word preview focus");
  assert(host.history.length === 0 && preview.querySelectorAll("ins").length === 2, "Word preview modified text");
  const original = html.style.fontSize;
  try {
    html.style.fontSize = base * 2 + "px";
    assert(html.scrollWidth <= html.clientWidth + 1 && apply.scrollWidth <= apply.clientWidth + 1, "Word preview overflow");
  } finally { html.style.fontSize = original; }
  findButton(pane, "Dismiss").click();
  await until(() => preview.textContent === "Use teh box to go." && !apply.disabled, "Word preview after dismissal");
  control("undo-dismiss").click();
  await until(() => preview.textContent === "Use the box to go." && !apply.disabled, "Word restored preview");
  // Word can notify the pane before acknowledging our own range writes.
  host.onSync = () => {
    if (host.pending.length) host.selectionChanged();
  };
  apply.focus();
  apply.click();
  await until(() => !improve.disabled && host.lines[0] === "We was ready. Use the box to go.", "Word selection apply");
  assert(control("status").textContent.includes("Changes applied") && control("passage").hidden &&
    !preview.textContent && !control("original").textContent, "Word preview not confirmed and cleared");
  host.onSync = undefined;
  host.selection = { index: 0, start: 0, end: 0 };
  improve.click();
  await until(() => !apply.disabled && preview.textContent === "We were ready. Use the box to go.", "Word paragraph preview");
  host.selectionChanged();
  await until(() => apply.disabled && !preview.textContent, "Word stale preview");
  improve.click();
  await until(() => !apply.disabled, "Word refreshed paragraph preview");
  control("cancel-passage").click();
  await until(() => apply.disabled && !preview.textContent && pane.activeElement === improve, "Word cancelled preview");
  assert(host.history.length === 2, "Word cancellation changed the document");
  improve.click();
  await until(() => !apply.disabled, "Word paragraph preview after cancellation");
  apply.focus();
  apply.click();
  await until(() => !improve.disabled && host.lines[0] === "We were ready. Use the box to go.", "Word paragraph apply");
  assert(!host.trackedSelections.size && host.history.length === 3, "Word leaked a selection or repeated an edit");
}
async function checkEditor() {
  editor.innerHTML = "<strong>We was ready.</strong> Today.";
  editor.focus();
  document.getSelection().collapse(editor.firstChild.firstChild, 4);
  await until(() => shadow?.host.isConnected && shadow.querySelector("button"), "browser badge");
  shadow.querySelector("button").click();
  findButton(shadow, "Dismiss").click();
  findButton(shadow, "Undo dismiss").click();
  assert(shadow.querySelector('[role="status"]').isConnected, "review status");
  const accept = findButton(shadow, "Accept");
  assert(accept, "native accept button");
  accept.click();
  await until(() => editor.firstChild.textContent === "We were ready.", "corrected formatted text");
  assert(editor.firstChild.tagName === "STRONG" && document.activeElement === editor, "formatting and focus");
  assert(document.execCommand("undo") && editor.textContent === "We was ready. Today.", "native undo");
  report("PASS Browser correction, dismissal, restore, formatting, focus and native undo");
  editor.setAttribute("data-typeon-ignore", "");
  const before = requests.length;
  editor.dispatchEvent(new InputEvent("input", { bubbles: true }));
  await new Promise(resolve => setTimeout(resolve, 500));
  assert(requests.length === before && !shadow.host.isConnected, "excluded editor requested a check");
  report("PASS Excluded editor stayed private");
}
if (document.readyState !== "complete") await new Promise(resolve => window.addEventListener("load", resolve));
start.disabled = false;
start.onclick = async () => {
  start.disabled = true;
  for (const run of [checkPanes, checkEditor]) {
    try { await run(); }
    catch (error) { report("FAIL " + error.message); }
  }
  editor.removeAttribute("data-typeon-ignore");
  start.textContent = "Run again";
  start.onclick = () => location.reload();
  start.disabled = false;
  start.focus();
  report("Finished");
};
