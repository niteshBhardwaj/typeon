import { WordAdapter } from "./word-adapter.mjs";
import { ReviewSession, createReviewChecker } from "./review.mjs";
import { connectAuthorship } from "./authorship-pane.mjs";
import { connectReports } from "./report-pane.mjs";
import { connectSources } from "./source-match-pane.mjs";
import { connectAiText } from "./ai-text-pane.mjs";
import { brandDescription, connectGuide, sameGuide } from "./guide-pane.mjs";
import { connectKnowledge } from "./knowledge-pane.mjs";
import { deploymentSensitivity, SensitivityDenied } from "./sensitivity.mjs";

const review = document.querySelector("#review");
const improve = document.querySelector("#improve");
const passageBox = document.querySelector("#passage");
const passageTitle = document.querySelector("#passage-title");
const passageBefore = document.querySelector("#passage-before");
const original = document.querySelector("#original");
const suggested = document.querySelector("#suggested");
const applyPassage = document.querySelector("#apply-passage");
const cancelPassage = document.querySelector("#cancel-passage");
const reviewDocument = document.querySelector("#review-document");
const undoDismiss = document.querySelector("#undo-dismiss");
const restoreAll = document.querySelector("#restore-all");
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
  selected: "Word selected the matching text.",
  applied: "Change applied. Use Word’s Undo to restore the original.",
  dismissed: "Suggestion dismissed.",
  restored: "Suggestion restored.",
  stale: "The document or selection changed. Review at the cursor again.",
  unavailable: "Word couldn’t verify the target text. Review at the cursor again.",
  unconfirmed: "Word couldn’t confirm the edit. Check the draft before trying again.",
  insertFailed: "Word couldn’t insert the correction. Check the draft for partial changes and check whether editing is restricted before reviewing again.",
  readonly: "Word is in viewing mode. Open Editing mode to accept a correction.",
  protected: "Word restricts editing in this document.",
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
let protection;
function canWrite() {
  if (webHost) return webHost.canWrite();
  return !protection?.blocked && Office.context.document.mode === Office.DocumentMode.ReadWrite;
}
let lastSection = null;
const sectionStarts = [0];
const sensitivity = deploymentSensitivity(document);
const elements = new Map();

function element(tag, text, className) {
  const node = document.createElement(tag);
  node.textContent = text;
  if (className) node.className = className;
  return node;
}

function renderPassage(scope) {
  const passage = scope?.passage;
  passageBox.hidden = !passage;
  original.textContent = "";
  suggested.replaceChildren();
  if (!passage) {
    passageBefore.open = false;
    return;
  }
  passageTitle.textContent = passage.selected ? "Improved selection" : "Improved paragraph";
  original.textContent = passage.original;
  const preview = session.preview;
  const count = preview?.changes.length ?? 0;
  applyPassage.textContent = count === 1 ? "Apply 1 change" : count ? `Apply ${count} changes` : "Apply changes";
  applyPassage.disabled = busy || !preview || !canWrite();
  if (!preview) {
    status.textContent = scope.items.length ? "These fixes can’t be combined. Dismiss individual suggestions or use Review at cursor." :
      scope.dismissed.length ? "All suggestions dismissed." : "No local changes suggested.";
    suggested.textContent = passage.original;
    return;
  }
  status.textContent = "Review the preview before applying it. Dismiss individual suggestions below.";
  let offset = passage.start;
  for (const change of preview.changes) {
    suggested.append(passage.original.slice(offset - passage.start, change.start - passage.start),
      element("ins", change.replacement));
    offset = change.end;
  }
  suggested.append(passage.original.slice(offset - passage.start));
}

function render(scope) {
  elements.clear();
  list.replaceChildren();
  consistencyList.replaceChildren();
  brandList.replaceChildren();
  renderPassage(scope);
  const last = scope?.dismissed.at(-1);
  undoDismiss.hidden = !last;
  restoreAll.hidden = (scope?.dismissed.length ?? 0) < 2;
  undoDismiss.textContent = last?.group ? "Undo group dismissal" : "Undo dismiss";
  if (!scope) {
    scopeText.textContent = "";
    return;
  }
  if (scope.page) lastSection = scope.page;

  const total = scope.paragraphs.length;
  const portion = scope.page ? scope.scanned ?
    ` in body paragraphs ${scope.page.start + 1}–${scope.page.start + scope.scanned}` : " in this section" :
    scope.mode === "document" ? scope.truncated ?
    ` of the first ${scope.scanned} document body paragraphs. Review stopped at the scan limit` :
    " in the document body" : " near the cursor";
  scopeText.textContent = scope.passage ? "Checked on this device." :
    `Reviewed ${total} ${total === 1 ? "paragraph" : "paragraphs"}${portion}.` +
    (scope.skipped ? ` Skipped ${scope.skipped} overlong ${scope.skipped === 1 ? "paragraph" : "paragraphs"}.` : "");
  const annotations = webHost ? "" : scope.annotationState === "unavailable" ? " Inline annotations are unavailable. Review in this list." :
    scope.annotationState === "partial" ? " Some suggestions are available only in this list." : "";
  if (!scope.passage) status.textContent = `${scope.items.length} writing suggestions and ${scope.consistency.length} consistency groups.${annotations}` +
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
    const context = item.displayText.slice(Math.max(0, item.start - 26), item.end + 38)
      .replace(/\ufffc+/g, "[field]")
      .replace(/^[\uDC00-\uDFFF]|[\uD800-\uDBFF]$/g, "");
    entry.append(element("strong", item.source === "organization" ? "Organization style" :
      item.category.charAt(0).toUpperCase() + item.category.slice(1)),
      element("p", `Original · ${item.original}`, "context"));
    if (item.paragraphNumber) entry.prepend(element("p", `Paragraph ${item.paragraphNumber}`, "context"));
    const preview = element("p", "", "wording");
    const showWording = () => {
      const value = item.replacements[item.selectedAlternative ?? 0];
      preview.textContent = value ? `Replace with ${value}` : "Remove the highlighted text";
    };
    if (item.replacements.length > 1) {
      const label = element("label", "Replacement");
      const alternative = document.createElement("select");
      for (const value of item.replacements)
        alternative.append(element("option", value || "Remove the highlighted text"));
      alternative.selectedIndex = item.selectedAlternative ?? 0;
      alternative.addEventListener("change", () => {
        if (!busy && session.choose(item, alternative.selectedIndex)) {
          showWording();
          if (scope.passage) renderPassage(scope);
        }
        else alternative.selectedIndex = item.selectedAlternative ?? 0;
      });
      preview.setAttribute("aria-live", "polite");
      label.append(alternative);
      entry.append(label);
    }
    showWording();
    entry.append(preview);
    if (item.category !== "clarity" && context !== item.original) entry.append(element("p", context, "context"));
    entry.append(element("p", item.explanation));
    const actions = element("div", "", "actions");
    const commands = scope.passage ? [["dismiss", "Dismiss"]] :
      [["replace", "Accept"], ["dismiss", "Dismiss"], ["select", "Go to text"]];
    for (const [kind, label] of commands) {
      const button = element("button", label, kind === "replace" ? "accept" : "");
      button.type = "button";
      button.addEventListener("click", () => act(item, kind));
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
  if (differentDocument) {
    reviewing = refreshRequested = false;
    clearTimeout(timer);
    lastSection = null;
    sectionStarts.splice(1);
    render(null);
    status.textContent = "";
    if (session?.scope) void session.clear().catch(() => {});
  }
  disabled ||= differentDocument || Boolean(sensitivity && !sensitivity.signal);
  const readOnly = !canWrite();
  webAccess.hidden = !differentDocument && !readOnly;
  if (!webAccess.hidden) webAccess.textContent = differentDocument ? "Reopen TypeOn in the current document to review it." :
    protection?.blocked ? "Word restricts editing in this document. You can still review suggestions and go to the text." :
    "Viewing mode. You can review suggestions here. Switch to Editing to accept them.";
  review.disabled = reviewDocument.disabled = improve.disabled = disabled;
  applyPassage.disabled = disabled || readOnly || !session?.preview;
  cancelPassage.disabled = disabled;
  sections.hidden = !(webHost && reviewing && mode === "document");
  previousSection.disabled = disabled || sectionStarts.length < 2;
  refreshSection.disabled = disabled;
  nextSection.disabled = disabled || lastSection?.next == null;
  disabled ||= !session?.scope;
  undoDismiss.disabled = disabled || !session?.lastDismissal;
  restoreAll.disabled = disabled || restoreAll.hidden;
  for (const choice of list.querySelectorAll("select")) choice.disabled = disabled;
  for (const button of document.querySelectorAll("#suggestions button, #consistency button"))
    button.disabled = disabled || readOnly && button.classList.contains("accept");
}

undoDismiss.addEventListener("click", () => {
  const last = session?.lastDismissal;
  if (last) void act(last.item, "restore", last.group, last);
});
applyPassage.addEventListener("click", () => {
  if (session?.scope?.passage && session.preview) void act(session.scope.passage, "replace");
});
cancelPassage.addEventListener("click", () => {
  if (!busy && session?.scope?.passage) {
    closePassage("Preview closed.");
    improve.focus();
  }
});

function closePassage(message) {
  reviewing = refreshRequested = false;
  clearTimeout(timer);
  // A Word edit can raise selection and content events before the final
  // read-back. Stop new writes now, release tracked ranges after it finishes.
  if (busy) session.invalidate();
  else void session.clear().catch(() => {});
  render(null);
  status.textContent = message;
  setControlsDisabled(busy);
}
restoreAll.addEventListener("click", () => {
  const last = session?.lastDismissal;
  if (last && !restoreAll.hidden) void act(last.item, "restoreAll", last.group, last);
});

async function act(item, action, group = false, dismissal = null) {
  if (busy || !session.scope || document.hidden) return;
  if (webHost && !webHost.isCurrent()) {
    setControlsDisabled(false);
    return;
  }
  const scope = session.scope;
  const applyingPassage = item === scope.passage && action === "replace";
  let restoreFocus = false;
  const targetList = group ? consistencyList : list;
  let index = dismissal?.index ?? (group ? scope.consistency : scope.items).indexOf(item);
  if (!applyingPassage && index < 0) return;
  for (const note of document.querySelectorAll(".edit-notice")) note.remove();
  if (action === "replace" && !canWrite()) {
    setControlsDisabled(false);
    status.textContent = actionStatus.readonly;
    return;
  }
  busy = true;
  setControlsDisabled(true);
  try {
    const permission = await sensitivity?.begin();
    if (session.scope !== scope) return;
    const verifyGuide = action === "replace" && item.source === "organization";
    const guide = verifyGuide ? await loadGuide() : null;
    if (session.scope !== scope) return;
    if (verifyGuide && !sameGuide(scope.guide, guide)) {
      await session.clear();
      render(null);
      status.textContent = "The style guide changed or is unavailable. Review the document again.";
      return;
    }
    if (permission) await sensitivity.verify(permission);
    const hasFocus = () => document.hasFocus() && !document.hidden && (!webHost || webHost.isCurrent()) &&
      (!sensitivity || sensitivity.current(permission));
    if (session.scope !== scope) return;
    const outcome = await (applyingPassage ? session.acceptPreview(item, hasFocus) :
      dismissal ? session.restore(dismissal, hasFocus, action === "restoreAll") :
      group ? session.actOnConsistency(item, action, hasFocus) : session.act(item, action, hasFocus));
    if (action !== "replace" && session.scope !== scope) return;
    if (outcome === "dismissed" || outcome === "restored") {
      if (outcome === "restored") index = (group ? scope.consistency : scope.items).indexOf(item);
      render(session.scope);
      restoreFocus = true;
    }
    if (action === "replace" && outcome !== "readonly" && outcome !== "structured") {
      if (applyingPassage) reviewing = false;
      // Keep the outcome visible and require fresh review before another replacement.
      await session.clear();
      render(null);
    }
    if (applyingPassage && outcome === "applied") status.textContent = "Changes applied. Use Word’s Undo to reverse the edits.";
    else if (action === "restoreAll" && outcome === "restored") status.textContent = "All dismissed suggestions and groups restored.";
    else if (group && outcome === "dismissed") status.textContent = "Consistency group dismissed.";
    else if (group && outcome === "restored") status.textContent = "Consistency group restored.";
    else if (group && outcome === "applied") status.textContent = "Consistency changes applied to the reviewed text.";
    else if (outcome === "structured" && !applyingPassage && session.scope === scope && targetList.children[index]) {
      // The pane's general status can be several screens above the clicked card.
      const note = element("p", "", "edit-notice");
      note.setAttribute("role", "status");
      targetList.children[index].append(note);
      note.textContent = actionStatus.structured;
      note.scrollIntoView({ block: "nearest" });
    }
    else if (outcome === "readonly" && protection?.blocked) status.textContent = actionStatus.protected;
    else if (actionStatus[outcome]) status.textContent = actionStatus[outcome];
  } catch (error) {
    if (!(error instanceof SensitivityDenied)) {
      // Even when a host response is lost, a replacement might have reached Word.
      await session.clear().catch(() => {});
      render(null);
      status.textContent = action === "replace" ? actionStatus.unconfirmed : actionStatus.unavailable;
    }
  } finally {
    if (mode === "improve" && !reviewing) await session.clear().catch(() => {});
    busy = false;
    setControlsDisabled(false);
    if (restoreFocus && session.scope === scope && document.hasFocus() &&
        (document.activeElement === document.body || document.activeElement === undoDismiss || document.activeElement === restoreAll)) {
      const neighbor = targetList.children[index] ?? targetList.children[index - 1];
      (neighbor?.querySelector("button:enabled") ?? list.querySelector("button:enabled") ??
        consistencyList.querySelector("button:enabled") ?? (!undoDismiss.hidden ? undoDismiss : review)).focus();
    }
    if (applyingPassage && !session.scope && document.hasFocus() && document.activeElement === document.body)
      improve.focus();
    if (refreshRequested && action !== "replace") scheduleRefresh();
    else refreshRequested = false;
  }
}

function scheduleRefresh() {
  if (!reviewing || document.hidden || sensitivity && !sensitivity.signal) return;
  if (webHost && !webHost.isCurrent()) {
    setControlsDisabled(busy);
    return;
  }
  if (mode === "improve") {
    closePassage("The text or selection changed. Choose Improve writing to preview it again.");
    return;
  }
  // Go to text can raise DocumentSelectionChanged before Word confirms the
  // selection. It should not invalidate a full-document review on either host.
  if (mode === "document") return;
  if (busy) {
    refreshRequested = true;
    session.invalidate();
    return;
  }
  session.invalidate();
  setControlsDisabled(false);
  clearTimeout(timer);
  timer = setTimeout(refresh, 250);
}

function webDocumentChanged(kind) {
  if (!reviewing || document.hidden) return;
  if (!webHost.isCurrent()) {
    setControlsDisabled(busy);
    return;
  }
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
  status.textContent = mode === "improve" ? "Checking on this device…" :
    mode === "document" ? "Checking the document body…" : "Checking nearby paragraphs…";
  try {
    const account = accountRevision;
    const permission = await sensitivity?.begin();
    if (!reviewing || account !== accountRevision || document.hidden) return;
    const guide = mode === "improve" ? null : await loadGuide();
    if (permission) await sensitivity.verify(permission);
    if (!reviewing || account !== accountRevision || document.hidden) return;
    const snapshot = await session.refresh(mode, guide, webHost && mode === "document" ? sectionStarts.at(-1) : 0);
    if (!reviewing || account !== accountRevision || document.hidden) return;
    if (snapshot) {
      render(snapshot);
      if (snapshot.passage && document.hasFocus()) passageTitle.focus();
    }
    else if (mode === "improve") {
      reviewing = false;
      status.textContent = "Select text within one body paragraph or place the cursor in it. The paragraph limit is 4,096 characters.";
    }
    else status.textContent = webHost && mode === "document" ? "Refresh the section to review it again." :
      "Place the cursor in the document body and review again.";
  } catch (error) {
    if (reviewing && !(error instanceof SensitivityDenied))
      status.textContent = "TypeOn couldn’t review this part of the document. Try again from the document body.";
  } finally {
    if (mode === "improve" && !reviewing) await session.clear().catch(() => {});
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
  if (!webHost && requirements.isSetSupported("WordApiDesktop", "1.4")) protection = { blocked: false };
  const createAdapter = authorship => new WordAdapter(Word, requirements.isSetSupported("WordApi", "1.7"),
    trackedChanges, authorship, sensitivity, webHost, canWrite, protection);
  const adapter = trackedChanges && Office.context.document.settings ? connectAuthorship(Office, createAdapter, sensitivity) : createAdapter();
  connectKnowledge(adapter, sensitivity);
  connectSources(adapter, sensitivity);
  connectAiText(adapter, sensitivity);
  if (!adapter.authorship) document.querySelector("#authorship-status").textContent =
    "Authorship requires WordApi 1.6 and document settings.";
  else {
    connectReports(adapter.authorship, sensitivity);
  }
  session = new ReviewSession(adapter, createReviewChecker(sensitivity), crypto.randomUUID());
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
    contentChanged: kind => {
      if (webHost) webDocumentChanged(kind);
      else if (mode === "improve") scheduleRefresh();
    },
    clicked: id => elements.get(session.annotationClicked(id))?.scrollIntoView({ block: "nearest" }),
    removed: ids => session.annotationsRemoved(ids),
  });
  // The host can change document or editing mode while focus is outside
  // the task pane, without raising a selection or paragraph event.
  let focusRevision = 0;
  window.addEventListener("focus", async () => {
    const revision = ++focusRevision;
    setControlsDisabled(busy);
    const scope = session.scope;
    if (!protection || !scope || busy || document.hidden) return;
    const current = () => revision === focusRevision && session.scope === scope && !busy && !document.hidden;
    // Refresh only host metadata. A failed probe preserves the previous state,
    // and every replacement still checks protection in its own Word batch.
    await adapter.refreshProtection(current).catch(() => {});
    if (!current()) return;
    setControlsDisabled(false);
    if (canWrite() && [actionStatus.readonly, actionStatus.protected].includes(status.textContent))
      status.textContent = "Editing is available again.";
  });
  setControlsDisabled(false);
  function startReview(selectedMode) {
    if (busy || document.hidden || sensitivity && !sensitivity.signal) return;
    mode = selectedMode;
    reviewing = true;
    lastSection = null;
    sectionStarts.splice(1);
    clearTimeout(timer);
    refresh();
  }
  review.addEventListener("click", () => startReview("cursor"));
  improve.addEventListener("click", () => startReview("improve"));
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
      if (mode === "improve") { closePassage(""); return; }
      clearTimeout(timer);
      session.invalidate();
      lastSection = null;
      render(null);
      status.textContent = mode === "document" && reviewing ?
        (webHost ? "Refresh the section to continue review." : "Review the document again to continue.") : "";
      if (!busy) void session.clear().catch(() => {});
    } else {
      setControlsDisabled(busy);
      scheduleRefresh();
    }
  });
}
