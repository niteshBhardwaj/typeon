(() => {
  if (globalThis.typeOnCompanionRunning) return;
  globalThis.typeOnCompanionRunning = true;

  const api = globalThis.browser ?? chrome;
  const { allowed, capture, getOrigin, readSettings, redactText, safeSuggestions, settingKeys, managedKeys,
    reviewScope, sameScope, sameSnapshot, suggestionRange, nativeEditRange } = globalThis.TypeOnBrowserPolicy;
  const origin = getOrigin(location.href);
  const markName = "typeon-writing-issue";
  const visibilityAttributes = ["style", "class", "hidden", "inert", "aria-hidden", "aria-readonly", "aria-disabled",
    "contenteditable", "autocomplete", "disabled", "readonly", "type", "data-typeon-ignore", "role", "g_editable",
    "aria-label", "aria-labelledby", "aria-controls", "aria-multiline", "aria-pressed", "data-tooltip",
    "data-qa", "data-smartmail", "data-draft-id",
    "data-confidential", "data-confidential-mode", "data-message-id", "data-channel-id", "data-thread-ts", "id",
    "data-mention-id", "data-stringify-type", "data-emoji"];
  let revision = 0;
  let timer;
  let root;
  let issues = [];
  let selected = 0;
  let active;
  let activePolicy;
  let showCard = false;
  let pointerAction = false;
  let composing = false;
  let actionPending = false;
  let restoredDraftSelection;
  const nativeUnavailable = new WeakSet();
  const observer = typeof MutationObserver === "function" ? new MutationObserver(schedule) : null;

  function clear() {
    CSS.highlights?.delete(markName);
    root?.remove();
    root = null;
    issues = [];
    selected = 0;
    active = null;
    activePolicy = null;
    showCard = false;
    actionPending = false;
    restoredDraftSelection = null;
    observer?.disconnect();
  }

  function invalidate() {
    revision++;
    clearTimeout(timer);
    clear();
  }

  function schedule() {
    invalidate();
    if (composing) return;
    const current = revision;
    timer = setTimeout(() => check(current).catch(() => {}), 180);
  }

  async function check(current, requestedDraft = null) {
    const policy = await readSettings(api);
    if (current !== revision) return;
    const scope = reviewScope(document, origin, policy);
    if (!scope) return;
    if (scope.manual && !sameScope(scope, requestedDraft)) {
      offerDraftCheck(scope);
      return;
    }
    const snapshot = capture(document, origin, policy, requestedDraft);
    if (!snapshot?.text) {
      if (scope.manual) offerDraftCheck(scope, "Place the cursor in a line of the draft.");
      return;
    }

    const masked = redactText(snapshot.text, policy.managed.redact);
    const result = await api.runtime.sendMessage({
      type: "typeon-check", revision: current, text: masked.text, policyKey: policy.managed.key,
    });
    if (current !== revision || result?.revision !== current) return;
    const latestPolicy = await readSettings(api);
    if (current !== revision || policy.managed.key !== latestPolicy.managed.key || !allowed(origin, latestPolicy)) return;
    const latest = capture(document, origin, latestPolicy, requestedDraft);
    if (!sameSnapshot(snapshot, latest)) return;
    issues = safeSuggestions(result, snapshot.text, masked.ranges);
    if (!issues.length) {
      if (scope.manual) offerDraftCheck(scope, "No suggestions for this line.");
      return;
    }

    active = snapshot;
    activePolicy = policy.managed.key;
    if (snapshot.runs && CSS.highlights && typeof Highlight === "function") {
      const ranges = issues.map(item => suggestionRange(document, snapshot, item)).filter(Boolean);
      CSS.highlights.set(markName, new Highlight(...ranges));
    }
    present();
    observeScope(snapshot);
  }

  function offerDraftCheck(scope, message = "") {
    active = scope;
    present(scope, message);
    observeScope(scope);
  }

  function observeScope({ field, compose, manual }) {
    observer?.observe(field, { subtree: true, childList: true, characterData: true, attributeFilter: visibilityAttributes });
    if (observer && field.parentElement) {
      observer.observe(field.parentElement, { childList: true, attributeFilter: visibilityAttributes });
      for (let parent = field.parentElement.parentElement; parent; parent = parent.parentElement)
        observer.observe(parent, { attributeFilter: visibilityAttributes });
    }
    if (manual && compose !== field)
      observer?.observe(compose, { subtree: true, childList: true, attributeFilter: visibilityAttributes });
  }

  function present(manualScope = null, manualMessage = "") {
    root = document.createElement("div");
    root.dataset.typeonCompanion = "";
    const shadow = root.attachShadow({ mode: "closed" });
    const stylesheet = document.createElement("style");
    stylesheet.textContent = `
      :host { position: fixed; z-index: 2147483647; display: block; color-scheme: light; }
      :host([hidden]) { display: none; }
      button { font: 600 13px system-ui; border: 0; border-radius: 6px; cursor: pointer; padding: 7px 11px;
               background: #165ac5; color: #fff; }
      button[hidden] { display: none; }
      button:disabled { opacity: .6; cursor: default; }
      section { background: #fff; color: #182033; border: 1px solid #a7b2c8; box-shadow: 0 4px 18px #172f5240;
                border-radius: 8px; padding: 12px; margin-top: 4px; min-width: 175px; font: 14px system-ui; }
      p { margin: 0 0 8px; }
      .actions { display: flex; flex-wrap: wrap; gap: 6px; }
      .navigation { margin-top: 8px; }
    `;
    const badge = document.createElement("button");
    badge.type = "button";
    root.addEventListener("pointerdown", event => {
      // Keep the caret in the editor while the user interacts with TypeOn.
      pointerAction = true;
      event.preventDefault();
      setTimeout(() => { pointerAction = false; }, 0);
    });
    if (manualScope) {
      badge.textContent = "Check draft";
      badge.setAttribute("aria-label", "Check the current Gmail draft");
      badge.addEventListener("click", event => {
        if (!event.isTrusted || composing || active !== manualScope) return;
        invalidate();
        const current = revision;
        check(current, manualScope).catch(() => { if (current === revision) schedule(); });
      });
      shadow.append(stylesheet, badge);
      if (manualMessage) {
        const feedback = document.createElement("section");
        feedback.setAttribute("role", "status");
        feedback.textContent = manualMessage;
        shadow.append(feedback);
      }
      document.documentElement.append(root);
      place();
      return;
    }
    badge.textContent = `TypeOn · ${issues.length}`;
    badge.setAttribute("aria-label", `Review ${issues.length} TypeOn suggestions`);
    badge.setAttribute("aria-expanded", "false");
    const card = document.createElement("section");
    card.hidden = true;
    card.setAttribute("aria-label", "TypeOn suggestion");
    const position = document.createElement("p");
    const correction = document.createElement("p");
    const message = document.createElement("p");
    message.setAttribute("role", "status");
    const actions = document.createElement("div");
    actions.className = "actions";
    const navigation = document.createElement("div");
    navigation.className = "actions navigation";
    navigation.hidden = issues.length < 2;
    const accept = button("Accept", () => perform(true));
    accept.dataset.testid = "typeon-accept-suggestion";
    const copy = button("Copy suggestion", () => perform(false));
    const previous = button("Previous", () => move(-1));
    const next = button("Next", () => move(1));
    actions.append(accept, copy);
    navigation.append(previous, next);
    card.append(position, correction, actions, navigation, message);
    shadow.append(stylesheet, badge, card);
    badge.addEventListener("click", () => {
      showCard = !showCard;
      badge.setAttribute("aria-expanded", String(showCard));
      card.hidden = !showCard;
    });
    function button(label, action) {
      const control = document.createElement("button");
      control.type = "button";
      control.textContent = label;
      control.addEventListener("click", action);
      return control;
    }

    function render() {
      const issue = issues[selected];
      position.textContent = `Suggestion ${selected + 1} of ${issues.length}`;
      correction.textContent = issue.replacements[0] ? `${issue.original} → ${issue.replacements[0]}` :
        `Remove “${issue.original}”`;
      accept.hidden = nativeUnavailable.has(active.field) || !nativeEditRange(document, active, issue);
      copy.hidden = !issue.replacements[0];
      accept.disabled = copy.disabled = actionPending;
      previous.disabled = actionPending || selected === 0;
      next.disabled = actionPending || selected === issues.length - 1;
    }

    function move(delta) {
      if (!active || actionPending) return;
      selected = Math.max(0, Math.min(issues.length - 1, selected + delta));
      message.textContent = "";
      render();
    }

    async function perform(edit) {
      if (actionPending || !active) return;
      const current = revision;
      const issue = issues[selected];
      actionPending = true;
      render();
      message.textContent = "";
      try {
        const policy = await readSettings(api);
        if (current !== revision) return;
        if (activePolicy !== policy.managed.key) { invalidate(); return; }
        const latest = capture(document, origin, policy, active);
        if (!sameSnapshot(active, latest)) { invalidate(); return; }
        if (edit) {
          applyNative(latest, issue, policy, current);
          if (current === revision) message.textContent = "Use Copy suggestion for this correction.";
        } else if (issue.replacements[0]) {
          await navigator.clipboard.writeText(issue.replacements[0]);
          if (current === revision) invalidate();
        }
      } catch {
        if (current === revision) message.textContent = edit ? "Use Copy suggestion for this correction." :
          "Clipboard unavailable.";
      } finally {
        if (current === revision) {
          actionPending = false;
          render();
        }
      }
    }

    render();
    document.documentElement.append(root);
    place();
  }

  function applyNative(snapshot, issue, policy, current) {
    if (nativeUnavailable.has(snapshot.field)) return;
    const target = nativeEditRange(document, snapshot, issue);
    const selection = document.getSelection();
    if (!target || !selection?.anchorNode || !selection.focusNode ||
        !snapshot.field.contains(selection.anchorNode) || !snapshot.field.contains(selection.focusNode))
      return;
    const prior = [selection.anchorNode, selection.anchorOffset, selection.focusNode, selection.focusOffset];
    const [expectedNode, expectedStart, expectedEnd] = [target.startContainer, target.startOffset, target.endOffset];
    try {
      selection.removeAllRanges();
      selection.addRange(target);
      if (current !== revision || selection.rangeCount !== 1 ||
          selection.anchorNode !== expectedNode || selection.anchorOffset !== expectedStart ||
          selection.focusNode !== expectedNode || selection.focusOffset !== expectedEnd ||
          !sameSnapshot(snapshot, capture(document, origin, policy, snapshot)))
        return;
      if (document.execCommand("insertText", false, issue.replacements[0])) {
        schedule();
        return;
      }
      nativeUnavailable.add(snapshot.field);
    } catch (error) {
      nativeUnavailable.add(snapshot.field);
      throw error;
    } finally {
      if (current === revision && sameSnapshot(snapshot, capture(document, origin, policy, snapshot))) {
        selection.setBaseAndExtent(...prior);
        if (snapshot.manual) restoredDraftSelection = { snapshot, policy, prior };
      }
    }
  }

  function place() {
    if (!root || !active) return;
    if (!active.field.isConnected) {
      invalidate();
      return;
    }
    const box = active.field.getBoundingClientRect();
    root.hidden = box.bottom <= 0 || box.top >= innerHeight || box.right <= 0 || box.left >= innerWidth;
    root.style.left = `${Math.max(4, Math.min(innerWidth - 210, box.right - 86))}px`;
    root.style.top = `${Math.max(4, Math.min(innerHeight - 110, box.top + 4))}px`;
  }

  document.addEventListener("focusin", schedule, true);
  document.addEventListener("focusout", () => {
    if (!pointerAction) { composing = false; invalidate(); }
  }, true);
  document.addEventListener("compositionstart", () => { composing = true; invalidate(); }, true);
  document.addEventListener("compositionend", () => { composing = false; schedule(); }, true);
  document.addEventListener("input", event => { if (!event.isComposing) schedule(); }, true);
  document.addEventListener("selectionchange", () => {
    const restored = restoredDraftSelection;
    restoredDraftSelection = null;
    if (restored) {
      // The editor queues selectionchange for our own restoration. Keep Copy available in that draft.
      const [anchorNode, anchorOffset, focusNode, focusOffset] = restored.prior;
      const selection = document.getSelection();
      if (selection?.anchorNode === anchorNode && selection.anchorOffset === anchorOffset &&
          selection.focusNode === focusNode && selection.focusOffset === focusOffset &&
          sameScope(restored.snapshot, reviewScope(document, origin, restored.policy))) return;
    }
    schedule();
  });
  document.addEventListener("pointerdown", event => {
    if (active?.host && !event.composedPath().includes(root)) schedule();
  }, true);
  document.addEventListener("visibilitychange", () => document.hidden ? invalidate() : schedule());
  window.addEventListener("blur", () => { composing = false; invalidate(); });
  window.addEventListener("focus", schedule);
  window.addEventListener("pagehide", invalidate);
  window.addEventListener("pageshow", schedule);
  window.addEventListener("hashchange", schedule);
  window.addEventListener("popstate", schedule);
  window.navigation?.addEventListener("currententrychange", schedule);
  window.addEventListener("scroll", place, true);
  window.addEventListener("resize", place);
  api.storage.onChanged.addListener((changes, area) => {
    const keys = area === "local" ? settingKeys : area === "managed" ? managedKeys : [];
    if (keys.some(key => Object.hasOwn(changes, key))) schedule();
  });
  schedule();
})();
