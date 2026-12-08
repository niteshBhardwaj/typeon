import { WordAdapter } from "./word-adapter.mjs";
import { ReviewSession } from "./review.mjs";
import { connectAuthorship } from "./authorship-pane.mjs";
import { connectReports } from "./report-pane.mjs";
import { connectSources } from "./source-match-pane.mjs";
import { connectAiText } from "./ai-text-pane.mjs";
import { brandDescription, connectGuide, sameGuide } from "./guide-pane.mjs";
import { connectKnowledge } from "./knowledge-pane.mjs";
import { deploymentSensitivity, SensitivityDenied } from "./sensitivity.mjs";

const review = document.querySelector("#review");
const reviewDocument = document.querySelector("#review-document");
const scopeText = document.querySelector("#scope");
const status = document.querySelector("#status");
const list = document.querySelector("#suggestions");
const consistencyList = document.querySelector("#consistency");
const brandList = document.querySelector("#brand-tone");
const sections = document.querySelector("#document-sections");
const previousSection = document.querySelector("#previous-section");
const refreshSection = document.querySelector("#refresh-section");
const nextSection = document.querySelector("#next-section");
const webAccess = document.querySelector("#web-review-access");
const actionStatus = {
  applied: "Change applied. Use Word’s Undo to restore the original.",
  dismissed: "Suggestion dismissed.",
  stale: "The document or selection changed. Review at the cursor again.",
  unavailable: "Word couldn’t verify the target text. Review at the cursor again.",
  unconfirmed: "Word couldn’t confirm the edit. Check the draft before trying again.",
  readonly: "Word is in viewing mode. Open Editing mode to accept a correction.",
  structured: "Word fields and content controls use manual editing. The correction is still available in the review.",
};

let session;
let reviewing = false;
let mode = "cursor";
let busy = false;
let refreshRequested = false;
let timer;
let loadGuide;
let accountRevision = 0;
let webHost;
let lastSection = null;
const sectionStarts = [0];
const sensitivity = deploymentSensitivity(document);
const elements = new Map();

function checkerWorker() {
  let next = 0;
  const pending = new Map();
  let worker = start();
  function stop(reason) {
    worker?.terminate();
    worker = undefined;
    for (const entry of pending.values()) entry.reject(reason);
    pending.clear();
  }
  function start() {
    const instance = new Worker(new URL("./checker-worker.mjs", import.meta.url), { type: "module" });
    instance.onmessage = ({ data: { id, error, result } }) => {
      const entry = pending.get(id);
      if (!entry) return;
      pending.delete(id);
      if (error) entry.reject(new Error(error));
      else entry.resolve(result);
    };
    instance.onerror = () => {
      if (worker === instance) stop(new Error("Checker worker stopped"));
    };
    return instance;
  }
  sensitivity?.onChanged(state => {
    if (state !== "allowed") stop(new SensitivityDenied());
  });
  return request => new Promise((resolve, reject) => {
    if (sensitivity && !sensitivity.signal) { reject(new SensitivityDenied()); return; }
    worker ??= start();
    const id = ++next;
    pending.set(id, { resolve, reject });
    worker.postMessage({ id, request });
  });
}

function element(tag, text, className) {
  const node = document.createElement(tag);
  node.textContent = text;
  if (className) node.className = className;
  return node;
}

function render(scope) {
  elements.clear();
  list.replaceChildren();
  consistencyList.replaceChildren();
  brandList.replaceChildren();
  if (!scope) {
    if (webHost) scopeText.textContent = "";
    return;
  }
  if (scope.page) lastSection = scope.page;

  const total = scope.paragraphs.length;
  const portion = scope.page ? scope.scanned ?
    ` in body paragraphs ${scope.page.start + 1}–${scope.page.start + scope.scanned}` : " in this section" :
    scope.mode === "document" ? scope.truncated ?
    ` of the first ${scope.scanned} document body paragraphs. Review stopped at the scan limit` :
    " in the document body" : " near the cursor";
  scopeText.textContent = `Reviewed ${total} ${total === 1 ? "paragraph" : "paragraphs"}${portion}.` +
    (scope.skipped ? ` Skipped ${scope.skipped} overlong ${scope.skipped === 1 ? "paragraph" : "paragraphs"}.` : "");
  const annotations = webHost ? "" : scope.annotationState === "unavailable" ? " Inline annotations are unavailable. Review in this list." :
    scope.annotationState === "partial" ? " Some suggestions are available only in this list." : "";
  status.textContent = `${scope.items.length} writing suggestions and ${scope.consistency.length} consistency groups.${annotations}` +
    (scope.oversizedGroups ? " Some consistency groups exceeded the 48-change review limit." : "");

  for (const { paragraph, feedback } of scope.brandTones) {
    const item = element("li", "");
    item.append(element("strong", "Brand tone · " + feedback.profile),
      element("p", "Paragraph " + paragraph + " · " + brandDescription(feedback)));
    brandList.append(item);
  }
  for (const item of scope.items) {
    const entry = document.createElement("li");
    entry.tabIndex = -1;
    const context = item.text.slice(Math.max(0, item.start - 26), item.end + 38);
    entry.append(element("strong", item.source === "organization" ? "Organization style" :
      item.category.charAt(0).toUpperCase() + item.category.slice(1)),
      element("p", `Original · ${item.original}`, "context"));
    if (item.paragraphNumber) entry.prepend(element("p", `Paragraph ${item.paragraphNumber}`, "context"));
    const [first] = item.replacements;
    let alternative;
    if (item.replacements.length > 1) {
      const label = element("label", "Replacement");
      alternative = document.createElement("select");
      const preview = element("p", first);
      for (const index of item.replacements.keys()) {
        const option = element("option", index === 0 ? "Recommended" : `Alternative ${index}`);
        option.value = index;
        alternative.append(option);
      }
      label.append(alternative);
      alternative.addEventListener("change", () => { preview.textContent = item.replacements[alternative.selectedIndex]; });
      entry.append(label, preview);
    } else {
      entry.append(element("p", `Replacement · ${first}`));
    }
    if (item.category !== "clarity" && context !== item.original) entry.append(element("p", context, "context"));
    entry.append(element("p", item.explanation));
    const actions = element("div", "", "actions");
    for (const [kind, label] of [["replace", "Accept"], ["dismiss", "Dismiss"], ["select", "Go to text"]]) {
      const button = element("button", label, kind === "replace" ? "accept" : "");
      button.type = "button";
      button.addEventListener("click", () => act(item, kind, false, alternative?.selectedIndex ?? 0));
      actions.append(button);
    }
    entry.append(actions);
    list.append(entry);
    elements.set(item, entry);
  }
  for (const group of scope.consistency) {
    const entry = document.createElement("li");
    entry.append(element("strong", `Consistency · ${group.label}`), element("p", group.explanation));
    const details = document.createElement("details");
    details.append(element("summary", `Preview ${group.changes.length} changes`));
    for (const change of group.changes) {
      details.append(element("p", `Paragraph ${change.paragraphNumber} · ${change.original} → ${change.replacement}`));
    }
    const actions = element("div", "", "actions");
    for (const [action, label] of [["replace", "Accept in reviewed text"], ["dismiss", "Dismiss group"]]) {
      const button = element("button", label, action === "replace" ? "accept" : "");
      button.type = "button";
      button.addEventListener("click", () => act(group, action, true));
      actions.append(button);
    }
    entry.append(details, actions);
    consistencyList.append(entry);
  }
}

function setControlsDisabled(disabled) {
  const differentDocument = Boolean(webHost && !webHost.isCurrent());
  disabled ||= differentDocument || Boolean(sensitivity && !sensitivity.signal);
  const readOnly = Boolean(webHost && !webHost.canWrite());
  webAccess.hidden = !differentDocument && !readOnly;
  if (!webAccess.hidden) webAccess.textContent = differentDocument ? "Reopen TypeOn in the current document to review it." :
    "Viewing mode. You can review suggestions here. Switch to Editing to accept them.";
  review.disabled = reviewDocument.disabled = disabled;
  sections.hidden = !(webHost && reviewing && mode === "document");
  previousSection.disabled = disabled || sectionStarts.length < 2;
  refreshSection.disabled = disabled;
  nextSection.disabled = disabled || lastSection?.next == null;
  for (const button of document.querySelectorAll("#suggestions button, #consistency button"))
    button.disabled = disabled || readOnly && button.classList.contains("accept");
}

async function act(item, action, group = false, alternative = 0) {
  if (busy || !session.scope) return;
  if (action === "replace" && webHost && !webHost.canWrite()) {
    setControlsDisabled(false);
    status.textContent = actionStatus.readonly;
    return;
  }
  busy = true;
  setControlsDisabled(true);
  try {
    const permission = await sensitivity?.begin();
    if (action === "replace" && item.source === "organization" &&
        !sameGuide(session.scope?.guide, await loadGuide())) {
      await session.clear();
      render(null);
      status.textContent = "The style guide changed or is unavailable. Review the document again.";
      return;
    }
    if (permission) await sensitivity.verify(permission);
    const hasFocus = () => document.hasFocus() && !document.hidden && (!webHost || webHost.isCurrent()) &&
      (!sensitivity || sensitivity.current(permission));
    const outcome = await (group ? session.actOnConsistency(item, action, hasFocus) :
      session.act(item, action, hasFocus, alternative));
    if (outcome === "dismissed") render(session.scope);
    if (action === "replace" && outcome !== "readonly" && outcome !== "structured") {
      // Keep the outcome visible and require fresh review before another replacement.
      await session.clear();
      render(null);
    }
    if (group && outcome === "applied") status.textContent = "Consistency changes applied to the reviewed text.";
    else if (actionStatus[outcome]) status.textContent = actionStatus[outcome];
  } catch (error) {
    if (!(error instanceof SensitivityDenied)) throw error;
  } finally {
    busy = false;
    setControlsDisabled(false);
    if (refreshRequested && action !== "replace") scheduleRefresh();
    else refreshRequested = false;
  }
}

function scheduleRefresh() {
  if (!reviewing || document.hidden || sensitivity && !sensitivity.signal) return;
  if (webHost && mode === "document") return; // Moving to a suggestion retains the document list.
  if (busy) {
    refreshRequested = true;
    session.invalidate();
    return;
  }
  if (mode === "document") return;
  session.invalidate();
  for (const button of list.querySelectorAll("button")) button.disabled = true;
  clearTimeout(timer);
  timer = setTimeout(refresh, 250);
}

function webDocumentChanged(kind) {
  if (!reviewing || document.hidden) return;
  if (mode !== "document") { scheduleRefresh(); return; }
  session.invalidate();
  lastSection = null;
  if (kind === "added" || kind === "deleted") sectionStarts.splice(1);
  render(null);
  setControlsDisabled(busy);
  status.textContent = "The document changed. Refresh the section to review it again.";
  if (!busy) void session.clear().catch(() => {});
}

async function refresh() {
  if (busy || document.hidden || sensitivity && !sensitivity.signal) return;
  busy = true;
  refreshRequested = false;
  setControlsDisabled(true);
  render(null);
  status.textContent = mode === "document" ? "Checking the document body…" : "Checking nearby paragraphs…";
  try {
    const permission = await sensitivity?.begin();
    const account = accountRevision;
    const guide = await loadGuide();
    if (permission) await sensitivity.verify(permission);
    if (account !== accountRevision || document.hidden) return;
    const snapshot = await session.refresh(mode, guide, webHost && mode === "document" ? sectionStarts.at(-1) : 0);
    if (snapshot) render(snapshot);
    else status.textContent = webHost && mode === "document" ? "Refresh the section to review it again." :
      "Place the cursor in the document body and review again.";
  } catch (error) {
    if (!(error instanceof SensitivityDenied))
      status.textContent = "TypeOn couldn’t review this part of the document. Try again from the document body.";
  } finally {
    busy = false;
    setControlsDisabled(false);
    if (refreshRequested) scheduleRefresh();
  }
}

Office.onReady(async ({ host, platform }) => {
  const pane = document.querySelector("#review-pane");
  const notice = document.querySelector("#sensitivity-status");
  let initialized = false;
  function activate() {
    if (initialized) return;
    initialized = true;
    void initializeWordFeatures(host, platform).catch(() => {
      if (!sensitivity || sensitivity.signal) status.textContent = "TypeOn couldn’t open review in Word.";
    });
  }
  if (sensitivity) {
    const showAccess = state => {
      const allowed = state === "allowed";
      pane.hidden = !allowed;
      notice.hidden = allowed;
      notice.textContent = state === "restricted" ? "This document’s sensitivity label turns off TypeOn checking." :
        state === "unlabeled" ? "This document needs an approved sensitivity label before TypeOn can check it." :
          "TypeOn can’t verify this document’s sensitivity label. Checking is off.";
      if (allowed) activate();
      else {
        reviewing = refreshRequested = false;
        clearTimeout(timer);
        if (session) void session.clear().catch(() => {});
        render(null);
        status.textContent = "";
      }
    };
    sensitivity.onChanged(showAccess);
    await sensitivity.refresh();
    showAccess(sensitivity.state);
    return;
  }
  pane.hidden = false;
  activate();
});

async function initializeWordFeatures(host, platform) {
  if (host !== Office.HostType.Word || !Office.context.requirements.isSetSupported("WordApi", "1.4")) {
    status.textContent = "Open this add-in in Word with WordApi 1.4 or later.";
    return;
  }

  const requirements = Office.context.requirements;
  if (platform === Office.PlatformType.OfficeOnline) {
    const loaded = Office.context.document;
    const url = loaded.url;
    const current = () => Office.context.document === loaded && loaded.url === url;
    webHost = { isCurrent: current, canWrite: () => current() && loaded.mode === Office.DocumentMode.ReadWrite };
  }
  const trackedChanges = requirements.isSetSupported("WordApi", "1.6");
  const createAdapter = authorship => new WordAdapter(Word, requirements.isSetSupported("WordApi", "1.7"),
    trackedChanges, authorship, sensitivity, webHost);
  const adapter = trackedChanges && Office.context.document.settings ? connectAuthorship(Office, createAdapter, sensitivity) : createAdapter();
  connectKnowledge(adapter, sensitivity);
  connectSources(adapter, sensitivity);
  connectAiText(adapter, sensitivity);
  if (!adapter.authorship) document.querySelector("#authorship-status").textContent =
    "Authorship requires WordApi 1.6 and document settings.";
  else {
    connectReports(adapter.authorship, sensitivity);
  }
  session = new ReviewSession(adapter, checkerWorker(), crypto.randomUUID());
  loadGuide = connectGuide(() => {
    accountRevision++;
    reviewing = false;
    lastSection = null;
    sectionStarts.splice(1);
    clearTimeout(timer);
    void session.clear().catch(() => {});
    render(null);
    setControlsDisabled(busy);
    status.textContent = "";
  });
  await adapter.listen({
    changed: scheduleRefresh,
    contentChanged: webHost ? webDocumentChanged : undefined,
    clicked: id => elements.get(session.annotationClicked(id))?.scrollIntoView({ block: "nearest" }),
    removed: ids => session.annotationsRemoved(ids),
  });
  setControlsDisabled(false);
  function startReview(selectedMode) {
    if (sensitivity && !sensitivity.signal) return;
    mode = selectedMode;
    reviewing = true;
    lastSection = null;
    sectionStarts.splice(1);
    clearTimeout(timer);
    refresh();
  }
  review.addEventListener("click", () => startReview("cursor"));
  reviewDocument.addEventListener("click", () => startReview("document"));
  if (webHost) {
    previousSection.addEventListener("click", () => {
      sectionStarts.pop();
      lastSection = null;
      void refresh();
    });
    refreshSection.addEventListener("click", refresh);
    nextSection.addEventListener("click", () => {
      if (lastSection?.next == null) return;
      sectionStarts.push(lastSection.next);
      lastSection = null;
      void refresh();
    });
  }
  document.addEventListener("visibilitychange", () => {
    if (document.hidden) {
      clearTimeout(timer);
      session.invalidate();
      if (webHost) {
        lastSection = null;
        render(null);
        status.textContent = mode === "document" ? "Refresh the section to continue review." : "";
        if (!busy) void session.clear().catch(() => {});
      }
    } else {
      setControlsDisabled(busy);
      scheduleRefresh();
    }
  });
}
