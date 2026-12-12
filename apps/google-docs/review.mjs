const checkButton = document.getElementById("check");
const restoreButton = document.getElementById("restore");
const restoreAllButton = document.getElementById("restore-all");
const clearButton = document.getElementById("clear");
const status = document.getElementById("status");
const results = document.getElementById("results");
const clipboard = document.getElementById("clipboard");
const replacement = document.getElementById("replacement");
const returnToCorrection = document.getElementById("return-to-correction");
const nativeConnection = document.getElementById("native-connection");
const nativeForm = document.getElementById("native-form");
const nativeCode = document.getElementById("native-code");
const nativeConnect = document.getElementById("native-connect");
const nativeStatus = document.getElementById("native-status");
const unavailable = {
  empty: "Select some text in the document, then check again.",
  unsupported: "Select text within one body paragraph or list item, then check again.",
  too_long: "Select a shorter passage, up to 4,096 characters.",
};
let analyze;
let active;
let revision = 0;
let checking = false;
let selecting = false;
let pendingPaste = null;
let native = null;

// Apps Script and extension callbacks can disappear if a connection closes.
// Settle the pending operation once, without replaying an edit or changing a later review.
async function hostReply(start) {
  let timer;
  try {
    return await new Promise((resolve, reject) => {
      timer = setTimeout(() => reject(new Error("No response from the editor")), 15_000);
      start(resolve, reject);
    });
  } finally {
    clearTimeout(timer);
  }
}

function docsCall(name, ...args) {
  return hostReply((resolve, reject) => {
    google.script.run.withSuccessHandler(resolve).withFailureHandler(reject)[name](...args);
  });
}

function writeReplacement(wording) {
  // Clipboard permission prompts can outlive the current review. On a
  // timeout use the manual copy path, never resume a paste on a late reply.
  return hostReply((resolve, reject) => Promise.resolve(navigator.clipboard.writeText(wording)).then(resolve, reject));
}

function nativeCall(id, message) {
  return hostReply((resolve, reject) => {
    chrome.runtime.sendMessage(id, message, response => {
      if (chrome.runtime.lastError) reject(new Error(chrome.runtime.lastError.message));
      else resolve(response);
    });
  });
}

if (typeof globalThis.chrome?.runtime?.sendMessage === "function") {
  nativeConnection.hidden = false;
  nativeForm.addEventListener("submit", async event => {
    event.preventDefault();
    if (!event.isTrusted || document.hidden || checking || selecting || pendingPaste) return;
    const pair = nativeCode.value.trim().match(/^([a-p]{32})\.([a-f0-9]{32})$/);
    if (!pair) { nativeStatus.textContent = "Enter the code from the extension popup."; return; }
    // Pairing changes which actions each result offers. Serialize it with review actions.
    selecting = true;
    const current = revision;
    const expired = () => document.hidden || current !== revision;
    updateControls();
    nativeStatus.textContent = "Connecting to this document…";
    try {
      const target = await docsCall("typeOnDocumentTarget");
      if (expired()) {
        nativeStatus.textContent = "Return to this document and connect again.";
        return;
      }
      const response = target && await nativeCall(pair[1], { type: "connect", documentId: target.documentId, code: pair[2] });
      if (expired()) {
        nativeStatus.textContent = "Return to this document and connect again.";
        return;
      }
      if (response?.status !== "connected" || typeof response.token !== "string" || !response.token) {
        nativeStatus.textContent = "Get a fresh pairing code from this Google Docs tab.";
        return;
      }
      native = { id: pair[1], token: response.token };
      nativeCode.value = "";
      clearResults();
      status.textContent = "Select text in the document to check again.";
      nativeStatus.textContent = "Connected to this document. Check a selection to use one-click Accept.";
    } catch {
      nativeStatus.textContent = "Open the TypeOn for Google Docs extension on this tab and try again.";
    } finally {
      selecting = false;
      updateControls();
    }
  });
}

function updateControls() {
  nativeConnect.disabled = nativeCode.disabled = checking || selecting || Boolean(pendingPaste);
  checkButton.disabled = !analyze || checking || selecting;
  clearButton.disabled = selecting || (!active && !checking);
  returnToCorrection.disabled = selecting || !pendingPaste?.copied;
  restoreButton.hidden = !active?.dismissed.length;
  restoreButton.disabled = restoreButton.hidden || selecting || Boolean(pendingPaste);
  restoreAllButton.hidden = (active?.dismissed.length ?? 0) < 2;
  restoreAllButton.disabled = restoreAllButton.hidden || selecting || Boolean(pendingPaste);
  for (const selector of ["button", "select"])
    results.querySelectorAll(selector).forEach(control => { control.disabled = selecting || Boolean(pendingPaste); });
}

function clearClipboard() {
  replacement.value = "";
  clipboard.hidden = true;
  returnToCorrection.hidden = true;
  pendingPaste = null;
}

function clearResults() {
  revision++;
  active = null;
  checking = false;
  results.replaceChildren();
  clearClipboard();
  updateControls();
}

function countMessage(count) {
  return count === 0 ? "No suggestions for this selection." : count === 1 ? "1 suggestion" : `${count} suggestions`;
}

async function checkSelection() {
  if (!analyze || checking || selecting || document.hidden) return;
  clearResults();
  const current = revision;
  checking = true;
  status.textContent = "Checking selected text…";
  updateControls();
  try {
    const selection = await docsCall("readTypeOnSelection");
    if (current !== revision) return;
    if (selection?.status !== "ready") {
      status.textContent = unavailable[selection?.status] ?? "TypeOn couldn’t read the current selection.";
      return;
    }
    const request = { schemaVersion: 1, editorId: "google-docs", paragraphId: "selection",
      revision: current, locale: "en-US", languageMode: "auto", preferencesVersion: 1, text: selection.text };
    const analysis = analyze(request);
    const matches = ["schemaVersion", "editorId", "paragraphId", "revision", "preferencesVersion"]
      .every(key => analysis[key] === request[key]);
    if (!matches || !Array.isArray(analysis.suggestions)) {
      status.textContent = "TypeOn couldn’t verify the result. Check the selection again.";
      return;
    }
    const suggestions = analysis.suggestions.filter(issue => Number.isInteger(issue?.start) &&
      Number.isInteger(issue.end) && issue.start >= 0 && issue.end > issue.start && issue.end <= selection.text.length &&
      issue.original === selection.text.slice(issue.start, issue.end) && !/\p{Cs}/u.test(issue.original) &&
      Array.isArray(issue.replacements))
      .map(issue => ({ ...issue, replacements: [...new Set(issue.replacements.filter(value =>
        typeof value === "string" && value !== issue.original && value.length <= 4096 &&
        !/[\p{Cc}\p{Cs}\u2028\u2029]/u.test(value)))] }))
      .filter(issue => issue.replacements.length);
    active = { scope: selection.review, selectionKey: selection.review.key, dismissed: [] };
    const scope = active;
    for (const issue of suggestions) renderSuggestion(scope, selection.text, issue);
    status.textContent = countMessage(suggestions.length);
  } catch {
    if (current === revision) status.textContent = "TypeOn couldn’t check the selection. Try again.";
  } finally {
    if (current === revision) {
      checking = false;
      updateControls();
    }
  }
}

function element(name, text, className) {
  const node = document.createElement(name);
  node.textContent = text;
  if (className) node.className = className;
  return node;
}

function renderSuggestion(scope, text, issue) {
  const entry = document.createElement("li");
  const current = () => entry.parentNode === results && scope === active && !selecting && !pendingPaste && !document.hidden;
  function action(label, invoke, className) {
    const button = element("button", label, className);
    button.type = "button";
    button.addEventListener("click", event => { if (current()) return invoke(event); });
    return button;
  }
  let proposed = issue.replacements[0];
  const category = typeof issue.category === "string" && issue.category.length ?
    issue.category[0].toUpperCase() + issue.category.slice(1) : "Suggestion";
  let before = Math.max(0, issue.start - 28);
  let after = Math.min(text.length, issue.end + 28);
  if (/[\uDC00-\uDFFF]/.test(text[before])) before++;
  if (/[\uD800-\uDBFF]/.test(text[after - 1])) after--;
  const context = element("p", text.slice(before, issue.start), "wording");
  context.append(element("strong", issue.original), text.slice(issue.end, after));
  entry.append(element("p", category, "category"), context);
  const preview = element("p", "", "wording");
  const buttons = document.createElement("div");
  buttons.className = "actions";
  const copy = action("Copy suggestion", () => copySuggestion(scope, proposed));
  function showWording() {
    preview.textContent = proposed ? `Replace with ${proposed}` : "Remove the highlighted text";
    copy.hidden = !proposed;
  }
  if (issue.replacements.length > 1) {
    const label = element("label", "Replacement");
    const choices = document.createElement("select");
    for (const value of issue.replacements)
      choices.append(element("option", value || "Remove the highlighted text"));
    choices.addEventListener("change", () => {
      if (!current()) return;
      proposed = issue.replacements[choices.selectedIndex] ?? issue.replacements[0];
      clearClipboard();
      showWording();
    });
    preview.setAttribute("aria-live", "polite");
    label.append(choices);
    entry.append(label);
  }
  showWording();
  if (native) {
    buttons.append(action("Accept", event => event.isTrusted ? applyNativeCorrection(scope, issue, proposed) : undefined, "primary"));
    buttons.append(action("Paste manually", () => acceptCorrection(scope, issue, proposed)));
  } else {
    buttons.append(action("Prepare edit", () => acceptCorrection(scope, issue, proposed), "primary"));
  }
  buttons.append(action("Go to text", () => selectCorrection(scope, issue)), copy);
  buttons.append(action("Dismiss", () => {
    if (scope !== active || selecting || pendingPaste) return;
    const next = entry.nextElementSibling;
    const neighbor = next ?? entry.previousElementSibling;
    scope.dismissed.push({ entry, next });
    entry.remove();
    clearClipboard();
    updateControls();
    status.textContent = results.children.length ? countMessage(results.children.length) : "All suggestions dismissed.";
    (neighbor?.querySelector("button") ?? restoreButton).focus();
  }));
  entry.append(preview, element("p", typeof issue.explanation === "string" ? issue.explanation : ""), buttons);
  results.append(entry);
}

function restoreDismissed(all) {
  if (document.hidden || selecting || pendingPaste || !active?.dismissed.length) return;
  const target = active.dismissed.at(-1).entry;
  do {
    const { entry, next } = active.dismissed.pop();
    results.insertBefore(entry, next);
  } while (all && active.dismissed.length);
  clearClipboard();
  updateControls();
  status.textContent = (all ? "All suggestions restored. " : "Suggestion restored. ") + countMessage(results.children.length);
  target.querySelector("button").focus();
}
restoreButton.addEventListener("click", () => restoreDismissed(false));
restoreAllButton.addEventListener("click", () => restoreDismissed(true));

async function applyNativeCorrection(scope, issue, wording) {
  if (scope !== active || selecting || pendingPaste || !native) return;
  selecting = true;
  clearClipboard();
  updateControls();
  status.textContent = "Checking the correction’s location and formatting…";
  let requested = false;
  try {
    const prepared = await docsCall("prepareTypeOnNativeCorrection", scope.scope, scope.selectionKey, issue.start, issue.end, wording);
    if (scope !== active || document.hidden) return;
    if (prepared?.status === "formatting") {
      status.textContent = "This correction touches a formatting boundary or link. Use Go to text and edit it in Docs.";
      return;
    }
    if (prepared?.status !== "prepared") {
      clearResults();
      status.textContent = "The selected text changed. Select the passage and check again.";
      return;
    }
    scope.selectionKey = prepared.key;
    google.script.host.editor.focus();
    const verification = await docsCall("verifyTypeOnNativeSelection", prepared.edit, prepared.key);
    if (scope !== active || document.hidden) return;
    if (verification?.status !== "ready") {
      clearResults();
      status.textContent = "The selected text changed. Select the passage and check again.";
      return;
    }
    requested = true;
    const result = await nativeCall(native.id, {
      type: "apply", token: native.token, documentId: prepared.edit.document, docsTab: prepared.edit.tab,
      issuedAt: Date.now(), id: crypto.randomUUID().replaceAll("-", ""), text: wording,
    });
    if (scope !== active || document.hidden) return;
    if (result?.status === "focus-changed") {
      clearResults();
      status.textContent = "The editor lost focus. Select the passage and check again.";
      return;
    }
    if (result?.status === "unavailable" || result?.status === "busy") {
      status.textContent = "TypeOn couldn’t use the native editor. Try Paste manually.";
      return;
    }
    // A lost or unfamiliar response can still mean the change reached Docs.
    // Verify the document before offering any further edit.
    status.textContent = "Confirming the change in Docs…";
    let confirmation;
    for (let attempt = 0; attempt < 4; attempt++) {
      if (scope !== active || document.hidden) return;
      confirmation = await docsCall("confirmTypeOnNativeCorrection", prepared.edit);
      if (confirmation?.status !== "pending") break;
      if (attempt < 3) await new Promise(resolve => setTimeout(resolve, 200));
    }
    if (scope !== active || document.hidden) return;
    clearResults();
    status.textContent = confirmation?.status === "applied" ? "Correction applied. Use Ctrl+Z in Docs to undo." :
      "TypeOn couldn’t confirm the edit. Check the document before trying again.";
  } catch {
    if (scope === active) {
      clearResults();
      status.textContent = requested ? "TypeOn couldn’t confirm the edit. Check the document before trying again." :
        "TypeOn couldn’t prepare the correction. Check the selection again.";
    }
  } finally {
    selecting = false;
    updateControls();
  }
}

async function prepareCorrection(scope, issue, wording) {
  const response = await docsCall("prepareTypeOnCorrection", scope.scope, scope.selectionKey, issue.start, issue.end, wording);
  if (scope !== active || document.hidden) return false;
  if (response?.status === "formatting") {
    clearClipboard();
    status.textContent = "This correction touches a formatting boundary or link. Use Go to text and edit it in Docs.";
    return false;
  }
  if (response?.status !== "prepared") {
    clearResults();
    status.textContent = "The selected text changed. Select the passage and check again.";
    return false;
  }
  scope.selectionKey = response.key;
  return true;
}

function returnFocusForNativeEdit(wording) {
  clearResults();
  status.textContent = wording ? "Press Ctrl+Shift+V in Docs to apply the correction. Use Ctrl+Z to undo." :
    "Press Delete in Docs to remove the selected text. Use Ctrl+Z to undo.";
  google.script.host.editor.focus();
}

async function acceptCorrection(scope, issue, wording) {
  if (scope !== active || selecting || pendingPaste) return;
  selecting = true;
  clearClipboard();
  updateControls();
  status.textContent = "Checking the correction’s location and formatting…";
  try {
    if (!await prepareCorrection(scope, issue, wording)) return;
    if (!wording) {
      returnFocusForNativeEdit(wording);
      return;
    }
    try {
      await writeReplacement(wording);
    } catch {
      if (scope !== active || document.hidden) return;
      pendingPaste = { scope, issue, wording, copied: false };
      replacement.value = wording;
      clipboard.hidden = false;
      returnToCorrection.hidden = false;
      replacement.focus();
      replacement.select();
      status.textContent = "Press Ctrl+C to copy the replacement, then choose Return to correction.";
      return;
    }
    if (scope === active && !document.hidden && await prepareCorrection(scope, issue, wording))
      returnFocusForNativeEdit(wording);
  } catch {
    if (scope === active) {
      clearResults();
      status.textContent = "TypeOn couldn’t prepare the correction. Check the selection again.";
    }
  } finally {
    selecting = false;
    updateControls();
  }
}

replacement.addEventListener("copy", event => {
  if (!pendingPaste || !event.isTrusted || replacement.selectionStart !== 0 ||
      replacement.selectionEnd !== pendingPaste.wording.length)
    return;
  pendingPaste.copied = true;
  updateControls();
});

returnToCorrection.addEventListener("click", async () => {
  const pending = pendingPaste;
  if (!pending?.copied || selecting || pending.scope !== active) return;
  const { scope, issue, wording } = pending;
  selecting = true;
  updateControls();
  try {
    if (await prepareCorrection(scope, issue, wording)) returnFocusForNativeEdit(wording);
  } catch {
    if (scope === active) {
      clearResults();
      status.textContent = "TypeOn couldn’t return to the correction. Check the selection again.";
    }
  } finally {
    selecting = false;
    updateControls();
  }
});

async function selectCorrection(scope, issue) {
  if (scope !== active || selecting || pendingPaste) return;
  selecting = true;
  updateControls();
  clearClipboard();
  try {
    const response = await docsCall("selectTypeOnCorrection", scope.scope, scope.selectionKey, issue.start, issue.end);
    if (scope !== active) return;
    if (response?.status !== "selected") {
      clearResults();
      status.textContent = "The selected text changed. Select the passage and check again.";
      return;
    }
    scope.selectionKey = response.key;
    status.textContent = "Correction selected in the document.";
    google.script.host.editor.focus();
  } catch {
    if (scope !== active) return;
    clearResults();
    status.textContent = "TypeOn couldn’t select that correction. Select the passage and check again.";
  } finally {
    selecting = false;
    updateControls();
  }
}

async function copySuggestion(scope, wording) {
  if (scope !== active || selecting || pendingPaste || !wording) return;
  selecting = true;
  clearClipboard();
  updateControls();
  try {
    await writeReplacement(wording);
    if (scope === active) status.textContent = "Suggestion copied.";
  } catch {
    if (scope !== active) return;
    replacement.value = wording;
    clipboard.hidden = false;
    replacement.focus();
    replacement.select();
    status.textContent = "Press Ctrl+C to copy the selected replacement.";
  } finally {
    selecting = false;
    updateControls();
  }
}

checkButton.addEventListener("click", checkSelection);
clearButton.addEventListener("click", () => {
  clearResults();
  status.textContent = "Select text in the document to check again.";
  checkButton.focus();
});
document.addEventListener("visibilitychange", () => {
  if (document.hidden && (active || checking || selecting)) {
    clearResults();
    status.textContent = "Select text in the document to check again.";
  }
});

try {
  const compressed = Uint8Array.from(atob(typeOnEngine), character => character.charCodeAt(0));
  const stream = new Blob([compressed]).stream().pipeThrough(new DecompressionStream("gzip"));
  analyze = await openChecker(await new Response(stream).arrayBuffer());
  status.textContent = "Ready to check the selection.";
} catch {
  status.textContent = "TypeOn couldn’t load its checker in this sidebar.";
}
updateControls();
