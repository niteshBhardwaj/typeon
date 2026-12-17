(() => {
  if (globalThis.typeOnCompanionRunning) return;

  const api = globalThis.browser ?? chrome;
  const { capture, getOrigin, readSettings, redactText, safeSuggestions, settingKeys, managedKeys,
    reviewScope, sameScope, sameSnapshot, suggestionRange, nativeEditRange, withDeadline } = globalThis.TypeOnBrowserPolicy;
  const origin = getOrigin(location.href);
  const categories = new Map([
    ["spelling", "Spelling"], ["grammar", "Grammar"], ["punctuation", "Punctuation"],
    ["clarity", "Clarity"], ["delivery", "Delivery"], ["fluency", "Fluency"],
    ["vocabulary", "Vocabulary"], ["consistency", "Consistency"],
  ]);
  const writingCategories = new Set(["clarity", "delivery", "fluency", "vocabulary", "consistency"]);
  const marks = ["typeon-spelling", "typeon-grammar", "typeon-clarity"];
  const visibilityAttributes = ["style", "class", "hidden", "inert", "aria-hidden", "aria-readonly", "aria-disabled",
    "contenteditable", "autocomplete", "disabled", "readonly", "type", "data-typeon-ignore", "role", "g_editable",
    "aria-label", "aria-labelledby", "aria-controls", "aria-multiline", "aria-pressed", "data-tooltip",
    "data-qa", "data-smartmail", "data-draft-id",
    "data-confidential", "data-confidential-mode", "data-message-id", "data-channel-id", "data-thread-ts", "id",
    "data-mention-id", "data-stringify-type", "data-emoji"];
  let revision = 0;
  let timer;
  let placementFrame;
  let root;
  let shortcut;
  let issues = [];
  let selected = 0;
  let active;
  let activePolicy;
  let showCard = false;
  let pointerAction = false;
  let composing = false;
  let actionPending = false;
  let restoredDraftSelection;
  let pendingReview;
  let nativeUnavailable = false;
  let editingField;
  const observer = typeof MutationObserver === "function" ? new MutationObserver(schedule) : null;

  function clear() {
    if (placementFrame !== undefined) {
      window.cancelAnimationFrame(placementFrame);
      placementFrame = undefined;
    }
    for (const name of marks) CSS.highlights?.delete(name);
    root?.remove();
    root = null;
    shortcut = null;
    issues = [];
    selected = 0;
    active = null;
    activePolicy = null;
    showCard = false;
    actionPending = false;
    nativeUnavailable = false;
    restoredDraftSelection = null;
    pendingReview = null;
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
    timer = setTimeout(() => check(current).catch(() => {}).finally(() => {
      if (revision === current) pendingReview = null;
    }), 180);
  }

  function verifyCaretLine(line) {
    // Scripted value changes may not fire input. Recheck permission and the
    // exact line before keeping its decisions, without resending unchanged text.
    const current = revision;
    clearTimeout(timer);
    timer = setTimeout(async () => {
      try {
        const policy = await currentSettings(current);
        if (current !== revision || active !== line) return;
        if (!policy) { invalidate(); return; }
        if (activePolicy !== policy.managed.key || !sameScope(line, reviewScope(document, origin, policy)) ||
            !sameSnapshot(line, capture(document, origin, policy))) schedule();
      } catch {
        if (current === revision) invalidate();
      }
    }, 180);
  }

  // Content scripts can survive revoked host access. Ask the background page
  // without sending any editor text before reading or acting on a field.
  async function currentSettings(current) {
    const policy = await withDeadline(readSettings(api)).catch(() => null);
    if (!policy || current !== revision || !reviewScope(document, origin, policy)) return null;
    const granted = await requestBackground({ type: "typeon-access", policyKey: policy.managed.key });
    return granted === true && current === revision ? policy : null;
  }

  async function requestBackground(message) {
    try {
      return await withDeadline(api.runtime.sendMessage(message));
    } catch {
      return null;
    }
  }

  async function check(current, requestedDraft = null) {
    const policy = await currentSettings(current);
    if (current !== revision || !policy) return;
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
    if (scope.manual) offerDraftCheck(scope, "", true);
    const result = await requestBackground({
      type: "typeon-check", revision: current, text: masked.text, policyKey: policy.managed.key,
    });
    if (current !== revision) return;
    const latestPolicy = await currentSettings(current);
    if (current !== revision) return;
    if (scope.manual) clear();
    if (!latestPolicy || policy.managed.key !== latestPolicy.managed.key) return;
    const valid = result?.revision === current && Array.isArray(result.suggestions);
    if (!valid) {
      // Only restore the prompt, never read a new draft or retry without a click.
      if (scope.manual && sameScope(scope, reviewScope(document, origin, latestPolicy)))
        offerDraftCheck(scope, "TypeOn couldn’t check this line. Choose Check draft to retry.");
      return;
    }
    const latest = capture(document, origin, latestPolicy, requestedDraft);
    if (!sameSnapshot(snapshot, latest)) {
      if (scope.manual && sameScope(scope, reviewScope(document, origin, latestPolicy)))
        offerDraftCheck(scope, "The draft changed. Check this line again.");
      return;
    }
    issues = safeSuggestions(result, snapshot.text, masked.ranges);
    if (!issues.length) {
      if (scope.manual) offerDraftCheck(scope, "No suggestions for this line.");
      return;
    }

    active = snapshot;
    activePolicy = policy.managed.key;
    present();
    updateHighlights();
    observeScope(snapshot);
  }

  // Reconcile only the untouched occurrences returned by a fresh check.
  // Occurrence IDs contain offsets, so an earlier edit can change every ID.
  function occurrence(item, start = item.start) {
    return JSON.stringify([item.source, item.category, item.ruleId, start, item.original]);
  }

  function afterCorrection(snapshot, edit, dismissed, alternatives) {
    if (snapshot.host || !snapshot.runs) return null;
    const value = edit.replacements[0];
    const delta = value.length - (edit.end - edit.start);
    const expected = {
      ...snapshot,
      text: snapshot.text.slice(0, edit.start) + value + snapshot.text.slice(edit.end),
      runs: snapshot.runs.map(run => ({
        ...run, start: run.start >= edit.end ? run.start + delta : run.start,
        end: run.end >= edit.end ? run.end + delta : run.end,
      })).filter(run => run.end > run.start),
    };
    const choices = new Map();
    function remember(item) {
      if (!item?.ruleId || item.start < edit.end && item.end > edit.start) return;
      const key = occurrence(item, item.start >= edit.end ? item.start + delta : item.start);
      if (alternatives.has(item)) choices.set(key, item.replacements[alternatives.get(item)]);
      return key;
    }
    for (const item of issues) if (alternatives.has(item)) remember(item);
    return { expected, policyKey: activePolicy, choices, open: showCard,
      dismissed: dismissed.map(([, item]) => [remember(item), item.replacements[alternatives.get(item) ?? 0]]),
      next: remember(issues[selected + 1] ?? issues[selected - 1]) };
  }

  function updateHighlights() {
    if (!active?.runs || !CSS.highlights || typeof Highlight !== "function") return;
    const groups = new Map(marks.map(name => [name, []]));
    for (const item of issues) {
      const range = suggestionRange(document, active, item);
      if (!range) continue;
      const name = item.category === "spelling" ? "typeon-spelling" :
        writingCategories.has(item.category) ? "typeon-clarity" : "typeon-grammar";
      groups.get(name).push(range);
    }
    for (const [name, ranges] of groups) {
      if (ranges.length) CSS.highlights.set(name, new Highlight(...ranges));
      else CSS.highlights.delete(name);
    }
  }

  function offerDraftCheck(scope, message = "", checking = false) {
    active = scope;
    present(scope, message, checking);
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

  function present(manualScope = null, manualMessage = "", checking = false) {
    const presentedRevision = revision;
    const cardRoot = document.createElement("div");
    const currentCard = () => presentedRevision === revision && active && root === cardRoot && !cardRoot.hidden;
    root = cardRoot;
    root.dataset.typeonCompanion = "";
    const shadow = root.attachShadow({ mode: "closed" });
    const stylesheet = document.createElement("style");
    stylesheet.textContent = `
      :host { position: fixed; z-index: 2147483647; display: block; color-scheme: light dark; width: max-content;
              max-width: calc(100vw - 12px); direction: ltr; text-align: start; letter-spacing: normal;
              --brand: #00695c; --on-brand: white; --paper: white; --ink: #182d2b; --muted: #496460;
              --stroke: #728985; --tint: #e8f5f1; }
      :host([hidden]) { display: none; }
      button { font: 600 13px/1.35 system-ui; border: 1px solid var(--stroke); border-radius: 8px;
               cursor: pointer; padding: 7px 10px; min-width: 0; max-width: 100%; overflow-wrap: anywhere;
               background: var(--paper); color: var(--ink); }
      button:enabled:hover { border-color: var(--brand); background: var(--tint); }
      button.primary { background: var(--brand); color: var(--on-brand); border-color: var(--brand); }
      button.primary:enabled:hover { background: var(--brand); text-decoration: underline; text-underline-offset: 3px; }
      button.badge { border-radius: 20px; box-shadow: 0 2px 8px #102e292b; }
      button[hidden] { display: none; }
      button:disabled { cursor: default; }
      .actions button:disabled { opacity: .6; }
      section { background: var(--paper); color: var(--ink); border: 1px solid var(--stroke);
                box-shadow: 0 6px 22px #102e292b; border-radius: 14px; padding: 14px; margin-top: 6px;
                width: min(316px, calc(100vw - 12px)); white-space: normal; overflow-wrap: anywhere;
                overflow: auto; overscroll-behavior: contain; max-height: calc(100vh - 58px);
                box-sizing: border-box; font: 14px/1.45 system-ui; }
      p { margin: 0 0 10px; }
      .position { font-weight: 650; color: var(--brand); }
      .change { padding: 9px 11px; background: var(--tint); border-inline-start: 3px solid var(--brand);
                border-radius: 4px 8px 8px 4px; font-weight: 600; white-space: pre-wrap; unicode-bidi: isolate; }
      .actions { display: flex; flex-wrap: wrap; gap: 7px; margin-block-end: 10px; }
      .navigation button { flex: 1 1 auto; }
      small { display: block; font-size: 12px; color: var(--muted); }
      .actions[hidden], p:empty { display: none; }
      button:focus-visible { outline: 2px solid Highlight; outline-offset: 2px; }
      @media (prefers-color-scheme: dark) {
        :host { --brand: #70e1c5; --on-brand: #06352f; --paper: #192729; --ink: #f0f9f7;
                --muted: #b0c6c1; --stroke: #839b96; --tint: #213d39; }
      }
      @media (prefers-reduced-motion: no-preference) and (forced-colors: none) {
        section { animation: appear .15s ease-out; }
        button { transition: transform .12s ease, background-color .12s ease; }
        button:enabled:active { transform: scale(.97); }
        @keyframes appear { from { transform: translateY(-3px); } }
      }
      @media (forced-colors: active) {
        section, .change { border-color: CanvasText; }
        button, button.primary { border-color: ButtonText; }
        .actions button:disabled { color: GrayText; opacity: 1; }
      }
    `;
    const badge = document.createElement("button");
    badge.className = "badge primary";
    badge.type = "button";
    badge.title = "Alt + Shift + R";
    badge.setAttribute("aria-keyshortcuts", "Alt+Shift+R");
    root.addEventListener("pointerdown", event => {
      if (!currentCard()) return;
      // Keep the caret in the editor while the user interacts with TypeOn.
      pointerAction = true;
      event.preventDefault();
      setTimeout(() => { pointerAction = false; }, 0);
    });
    if (manualScope) {
      badge.disabled = checking;
      badge.textContent = checking ? "Checking draft…" : "Check draft";
      badge.setAttribute("aria-label", checking ? "Checking this draft line" : "Check the current Gmail draft");
      badge.setAttribute("aria-busy", String(checking));
      shortcut = event => {
        if (!checking && event.code === "KeyR") return () => requestCheck(event);
      };
      badge.addEventListener("click", requestCheck);
      function requestCheck(event) {
        if (checking || !currentCard() || !event.isTrusted || composing || active !== manualScope) return;
        invalidate();
        const current = revision;
        check(current, manualScope).catch(() => { if (current === revision) schedule(); });
      }
      shadow.append(stylesheet, badge);
      if (manualMessage) {
        const feedback = document.createElement("section");
        feedback.setAttribute("role", "status");
        feedback.textContent = manualMessage;
        shadow.append(feedback);
      }
      (document.body ?? document.documentElement).append(root);
      place();
      return;
    }
    badge.textContent = `TypeOn · ${issues.length}`;
    badge.setAttribute("aria-label", `Review ${issues.length} TypeOn suggestions`);
    badge.setAttribute("aria-expanded", "false");
    badge.setAttribute("aria-controls", "typeon-review");
    const card = document.createElement("section");
    card.id = "typeon-review";
    card.hidden = true;
    card.setAttribute("aria-label", "TypeOn suggestion");
    const position = document.createElement("p");
    position.className = "position";
    const correction = document.createElement("p");
    correction.className = "change";
    const explanation = document.createElement("p");
    const announcement = document.createElement("p");
    announcement.setAttribute("role", "status");
    announcement.setAttribute("aria-atomic", "true");
    announcement.style.cssText = "position:absolute;width:1px;height:1px;overflow:hidden;clip-path:inset(50%)";
    const manual = document.createElement("p");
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
    const dismissed = [];
    const alternatives = new WeakMap();
    const resume = pendingReview && pendingReview.policyKey === activePolicy &&
      sameSnapshot(pendingReview.expected, active);
    if (resume) {
      const byOccurrence = new Map(issues.map(item => [occurrence(item), item]));
      for (const [key, wording] of pendingReview.choices) {
        const item = byOccurrence.get(key);
        const index = item?.replacements.indexOf(wording);
        if (index >= 0) alternatives.set(item, index);
      }
      // Replay in dismissal order so Undo restores each original list position.
      for (const [key, wording] of pendingReview.dismissed) {
        const item = byOccurrence.get(key);
        const option = item?.replacements.indexOf(wording) ?? -1;
        if (option < 0) continue;
        alternatives.set(item, option);
        const index = issues.indexOf(item);
        if (index >= 0) dismissed.push([index, issues.splice(index, 1)[0]]);
      }
      selected = Math.max(0, issues.indexOf(byOccurrence.get(pendingReview.next)));
    }
    const selectedOption = () => alternatives.get(issues[selected]) ?? 0;
    const choose = button("Another option", () => {
      if (!active || actionPending || !issues.length) return;
      alternatives.set(issues[selected], (selectedOption() + 1) % choices().length);
      message.textContent = "";
      render();
    });
    const dismiss = button("Dismiss", () => {
      if (!active || actionPending || !issues.length) return;
      dismissed.push([selected, issues.splice(selected, 1)[0]]);
      selected = Math.max(0, Math.min(selected, issues.length - 1));
      message.textContent = "Suggestion dismissed.";
      updateHighlights();
      render();
    });
    function restore(all) {
      if (!active || actionPending || !dismissed.length) return;
      const target = dismissed.at(-1)[1];
      do {
        const [index, issue] = dismissed.pop();
        issues.splice(index, 0, issue);
      } while (all && dismissed.length);
      selected = issues.indexOf(target);
      message.textContent = all ? "All suggestions restored." : "Suggestion restored.";
      updateHighlights();
      render();
    }
    const undo = button("Undo dismiss", () => restore(false));
    const restoreAll = button("Restore all", () => restore(true));
    actions.append(accept, copy, choose, dismiss, undo, restoreAll);
    navigation.append(previous, next);
    card.append(position, correction, explanation, manual, actions, navigation, message);
    const keys = document.createElement("small");
    const shortcuts = new Map([
      ["ArrowLeft", [previous, "← previous"]], ["ArrowRight", [next, "→ next"]],
      ["KeyO", [choose, "O next option"]], ["KeyC", [copy, "C copy"]],
      ["Enter", [accept, "Enter accept"]], ["KeyD", [dismiss, "D dismiss"]], ["KeyU", [undo, "U restore"]],
      ["KeyA", [restoreAll, "A restore all"]],
    ]);
    for (const [code, [control]] of shortcuts)
      control.setAttribute("aria-keyshortcuts", "Alt+Shift+" + code.replace(/^Key/, ""));
    let spokenChange = "";
    card.append(keys);
    shadow.append(stylesheet, badge, card, announcement);
    shortcut = event => {
      if (event.code === "KeyR" || (event.key === "Escape" && showCard)) return toggle;
      if (!showCard || actionPending) return;
      const control = shortcuts.get(event.code === "NumpadEnter" ? "Enter" : event.code)?.[0];
      if (!control || control.hidden || control.disabled) return;
      return () => control.click();
    };
    badge.addEventListener("click", toggle);
    function toggle() {
      if (!currentCard()) return;
      showCard = !showCard;
      badge.setAttribute("aria-expanded", String(showCard));
      card.hidden = !showCard;
      announce();
      place();
    }

    function announce() {
      const hints = [...shortcuts.values()].filter(([control]) => !control.hidden && !control.disabled)
        .map(([, hint]) => hint);
      keys.textContent = (hints.length ? "Alt + Shift with " + hints.join(", ") + ". " : "") + "Esc closes.";
      announcement.textContent = showCard
        ? [position.textContent, spokenChange, explanation.textContent, manual.textContent].filter(Boolean).join(". ")
        : "";
    }
    function button(label, action) {
      const control = document.createElement("button");
      control.type = "button";
      control.textContent = label;
      control.addEventListener("click", () => {
        // A delayed activation belongs to the card that displayed the wording.
        if (currentCard() && showCard && !control.hidden && !control.disabled) return action();
      });
      return control;
    }

    function choices() {
      return issues[selected].replacements;
    }

    function currentIssue() {
      return { ...issues[selected], replacements: [choices()[selectedOption()]] };
    }

    function render() {
      navigation.hidden = issues.length < 2;
      undo.hidden = !dismissed.length;
      undo.className = issues.length ? "" : "primary";
      restoreAll.hidden = dismissed.length < 2;
      restoreAll.disabled = undo.disabled = choose.disabled = dismiss.disabled = actionPending;
      badge.textContent = `TypeOn · ${issues.length}`;
      badge.setAttribute("aria-label", issues.length
        ? `Review ${issues.length} TypeOn suggestion${issues.length === 1 ? "" : "s"}` : "Review dismissed suggestions");
      dismiss.hidden = !issues.length;
      if (!issues.length) {
        position.textContent = "All suggestions dismissed.";
        correction.textContent = explanation.textContent = manual.textContent = message.textContent = "";
        accept.hidden = copy.hidden = choose.hidden = true;
        previous.disabled = next.disabled = true;
        spokenChange = "";
        announce();
        place();
        return;
      }
      const issue = currentIssue();
      const count = choices().length;
      choose.hidden = count <= 1;
      choose.textContent = `Option ${selectedOption() + 1} of ${count} · Next`;
      const label = categories.get(issue.category);
      position.textContent = `Suggestion ${selected + 1} of ${issues.length}` + (label ? " · " + label : "");
      explanation.textContent = issue.explanation ?? "";
      correction.textContent = issue.replacements[0] ? `${issue.original} → ${issue.replacements[0]}` :
        `Remove “${issue.original}”`;
      spokenChange = issue.replacements[0]
        ? `Replace "${issue.original}" with "${issue.replacements[0]}"`
        : correction.textContent;
      if (count > 1) spokenChange += `. Option ${selectedOption() + 1} of ${count}`;
      accept.hidden = nativeUnavailable || !nativeEditRange(document, active, issue);
      copy.hidden = !issue.replacements[0];
      accept.className = "primary";
      copy.className = accept.hidden ? "primary" : "";
      manual.textContent = accept.hidden && copy.hidden ? "Remove this text manually in your editor." : "";
      accept.setAttribute("aria-label", issue.replacements[0]
        ? `Accept replacement of "${issue.original}" with "${issue.replacements[0]}"`
        : `Accept removal of "${issue.original}"`);
      dismiss.setAttribute("aria-label", `Dismiss suggestion for "${issue.original}"`);
      accept.disabled = copy.disabled = actionPending;
      previous.disabled = actionPending || selected === 0;
      next.disabled = actionPending || selected === issues.length - 1;
      announce();
      if (showCard) place();
    }

    function move(delta) {
      if (!active || actionPending || !issues.length) return;
      selected = Math.max(0, Math.min(issues.length - 1, selected + delta));
      message.textContent = "";
      render();
    }

    async function perform(edit) {
      if (actionPending || !active) return;
      const current = revision;
      if (!issues.length) return;
      const issue = currentIssue();
      actionPending = true;
      render();
      message.textContent = "";
      try {
        const policy = await currentSettings(current);
        if (current !== revision) return;
        if (!policy || activePolicy !== policy.managed.key) { invalidate(); return; }
        const latest = capture(document, origin, policy, active);
        if (!sameSnapshot(active, latest)) { invalidate(); return; }
        if (edit) {
          applyNative(latest, issue, policy, current, afterCorrection(latest, issue, dismissed, alternatives));
          if (current === revision) message.textContent = issue.replacements[0]
            ? "Use Copy suggestion for this correction." : "The editor didn't confirm removal.";
        } else if (issue.replacements[0]) {
          await withDeadline(navigator.clipboard.writeText(issue.replacements[0]));
          if (current === revision) message.textContent = "Suggestion copied.";
        }
      } catch {
        if (current === revision) message.textContent = !edit ? "Clipboard unavailable." :
          issue.replacements[0] ? "Use Copy suggestion for this correction." : "The editor didn't confirm removal.";
      } finally {
        if (current === revision) {
          actionPending = false;
          render();
        }
      }
    }

    render();
    (document.body ?? document.documentElement).append(root);
    if (resume && pendingReview.open) toggle();
    else place();
  }

  function applyNative(snapshot, issue, policy, current, followUp) {
    if (nativeUnavailable) return;
    const target = nativeEditRange(document, snapshot, issue);
    const selection = document.getSelection();
    if (!target || !selection?.anchorNode || !selection.focusNode ||
        !snapshot.field.contains(selection.anchorNode) || !snapshot.field.contains(selection.focusNode))
      return;
    const prior = [selection.anchorNode, selection.anchorOffset, selection.focusNode, selection.focusOffset];
    const [expectedNode, expectedStart, expectedEnd] = [target.startContainer, target.startOffset, target.endOffset];
    let attempted = false;
    try {
      selection.removeAllRanges();
      selection.addRange(target);
      if (current !== revision || selection.rangeCount !== 1 ||
          selection.anchorNode !== expectedNode || selection.anchorOffset !== expectedStart ||
          selection.focusNode !== expectedNode || selection.focusOffset !== expectedEnd ||
          !sameSnapshot(snapshot, capture(document, origin, policy, snapshot)))
        return;
      const value = issue.replacements[0];
      if (expectedStart >= expectedEnd || selection.isCollapsed) return;
      // Editors can report success or emit input while vetoing the edit.
      // Check the actual result once before retiring this review.
      attempted = true;
      editingField = snapshot.field;
      try {
        if (value === "") document.execCommand("delete", false);
        else document.execCommand("insertText", false, value);
      } finally {
        editingField = undefined;
      }
    } finally {
      if (current === revision && sameSnapshot(snapshot, capture(document, origin, policy, snapshot))) {
        if (attempted) nativeUnavailable = true;
        selection.setBaseAndExtent(...prior);
        if (snapshot.manual) restoredDraftSelection = { snapshot, policy, prior };
      } else if (current === revision) {
        schedule();
        if (attempted && !composing && !document.hidden && document.hasFocus() && document.activeElement === snapshot.field)
          pendingReview = followUp;
      }
    }
  }

  function queuePlacement() {
    if (!root || placementFrame !== undefined) return;
    placementFrame = window.requestAnimationFrame(() => {
      placementFrame = undefined;
      place();
    });
  }

  function place() {
    if (!root || !active) return;
    if (!active.field.isConnected) {
      invalidate();
      return;
    }
    const box = active.field.getBoundingClientRect();
    root.hidden = box.bottom <= 0 || box.top >= innerHeight || box.right <= 0 || box.left >= innerWidth;
    if (root.hidden) return;
    const width = root.offsetWidth || 100;
    const height = root.offsetHeight || 36;
    root.style.left = `${Math.max(6, Math.min(innerWidth - width - 6, box.right - width))}px`;
    // Prefer the space below or above a short field so the correction
    // doesn't cover the sentence. Keep the card in view for tall editors.
    const top = box.bottom + 6 + height <= innerHeight - 6 ? box.bottom + 6 :
      box.top - height >= 12 ? box.top - height - 6 : box.top + 4;
    root.style.top = `${Math.max(6, Math.min(innerHeight - height - 6, top))}px`;
  }

  document.addEventListener("keydown", event => {
    // Never move focus away from the exact editor snapshot being reviewed.
    if (!event.isTrusted || event.defaultPrevented || event.repeat || event.isComposing || composing ||
        !active || !root || root.hidden || document.activeElement !== active.field ||
        event.metaKey || event.ctrlKey || event.getModifierState?.("AltGraph")) return;
    const plainEscape = event.key === "Escape" && !event.altKey && !event.shiftKey;
    if (!plainEscape && !(event.altKey && event.shiftKey)) return;
    const invoke = shortcut?.(event);
    if (!invoke) return;
    event.preventDefault();
    event.stopPropagation();
    invoke();
  }, true);
  document.addEventListener("focusin", schedule, true);
  document.addEventListener("focusout", () => {
    if (!pointerAction) { composing = false; invalidate(); }
  }, true);
  document.addEventListener("compositionstart", () => { composing = true; invalidate(); }, true);
  document.addEventListener("compositionend", () => { composing = false; schedule(); }, true);
  document.addEventListener("input", event => {
    if (!event.isComposing && !(editingField && event.target === editingField)) schedule();
  }, true);
  document.addEventListener("selectionchange", () => {
    // Moving within the same ordinary rich-text line doesn't alter its text.
    // Input and DOM mutations still invalidate it. Host composers keep their
    // stricter selection rules, including Gmail's explicit draft check.
    const line = pendingReview?.expected ?? active;
    if (line && !line.host && line.field === document.activeElement) {
      if (line.runs) {
        const focus = document.getSelection()?.focusNode;
        if (line.runs.some(run => run.node === focus)) {
          // An accepted edit already has a fresh check scheduled. Never
          // replace it with a validation of the old review.
          if (line === active) verifyCaretLine(line);
          return;
        }
      } else {
        const caret = line.field.selectionStart;
        if (caret !== null && caret >= line.start && caret <= line.start + line.text.length) {
          verifyCaretLine(line);
          return;
        }
      }
    }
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
  window.addEventListener("scroll", queuePlacement, true);
  window.addEventListener("resize", queuePlacement);
  api.storage.onChanged.addListener((changes, area) => {
    const keys = area === "local" ? settingKeys : area === "managed" ? managedKeys : [];
    if (keys.some(key => Object.hasOwn(changes, key))) schedule();
  });
  // A saved preference can survive a missing content script. Confirm only
  // this document's origin, without reading the editor or starting a check.
  api.runtime.onMessage.addListener((message, sender, respond) => {
    if (message?.type === "typeon-ready" && sender.id === api.runtime.id)
      respond(origin);
  });
  globalThis.typeOnCompanionRunning = true;
  schedule();
})();
