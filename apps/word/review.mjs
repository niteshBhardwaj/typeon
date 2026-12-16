import { sameGuide } from "./guide-pane.mjs";
import { SensitivityDenied } from "./sensitivity.mjs";
import { MAX_PARAGRAPH_UNITS } from "./word-adapter.mjs";

const RESULT_KEYS = ["schemaVersion", "editorId", "paragraphId", "revision", "preferencesVersion"];
const MAX_GROUP_CHANGES = 48;

// Word may include nested field instructions and results in reviewed text.
// Keep one placeholder per UTF-16 unit so every surrounding offset stays exact.
function maskFields(text) {
  if (!text.includes("\u0013")) return text;
  let depth = 0;
  return text.replace(/[\s\S]/g, unit => {
    if (unit === "\u0013") depth++;
    if (!depth) return unit;
    if (unit === "\u0015") depth--;
    return "\ufffc";
  });
}
const LOCAL_CATEGORIES = new Set(["grammar", "spelling", "punctuation", "clarity", "fluency", "consistency", "vocabulary"]);

export const CONSISTENCY_LABELS = {
  "consistency.date-style": "Date format",
  "consistency.quotation-marks": "Quotation marks",
  "consistency.email-hyphenation": "Email spelling",
};

// A stalled worker must release the pane so the next review can start fresh.
// Never retry a captured paragraph automatically after losing the worker.
export function createReviewChecker(sensitivity,
    createWorker = () => new Worker(new URL("./checker-worker.mjs", import.meta.url), { type: "module" }),
    timeoutMs = 15_000) {
  let next = 0;
  const pending = new Map();
  let worker;

  function stop(reason) {
    const old = worker;
    worker = undefined;
    old?.terminate();
    for (const entry of pending.values()) {
      clearTimeout(entry.timer);
      entry.reject(reason);
    }
    pending.clear();
  }

  function start() {
    const instance = createWorker();
    instance.onmessage = ({ data }) => {
      if (worker !== instance) return;
      const entry = pending.get(data?.id);
      if (!entry) return;
      pending.delete(data.id);
      clearTimeout(entry.timer);
      if (data.error || !data.result) entry.reject(new Error("Checker could not analyze the paragraph"));
      else entry.resolve(data.result);
    };
    instance.onerror = instance.onmessageerror = () => {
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
    const timer = setTimeout(() => {
      if (pending.has(id)) stop(new Error("Checker timed out"));
    }, timeoutMs);
    pending.set(id, { resolve, reject, timer });
    try {
      worker.postMessage({ id, request });
    } catch (error) {
      stop(error);
    }
  });
}

export class ReviewSession {
  #revision = 0;
  #claimed = new Set();
  #scope;

  constructor(adapter, analyze, editorId) {
    this.adapter = adapter;
    this.analyze = analyze;
    this.editorId = editorId;
  }

  get scope() {
    return this.#scope?.revision === this.#revision ? this.#scope : null;
  }

  invalidate() {
    this.#revision++;
  }

  async clear() {
    this.invalidate();
    const obsolete = this.#scope;
    this.#scope = null;
    this.#claimed.clear();
    if (obsolete) await this.adapter.release(obsolete);
  }

  async refresh(mode = "cursor", guide = null, offset = 0) {
    if (mode === "improve") guide = null;
    const revision = ++this.#revision;
    const current = () => revision === this.#revision;
    const previous = this.#scope;
    this.#scope = null;
    this.#claimed.clear();
    if (previous) await this.adapter.release(previous);
    if (!current()) return null;

    const scope = await this.adapter.capture(current, mode, offset);
    if (!scope) return null;
    try {
      if (mode === "improve" && !scope.passage) return null;
      const items = [];
      const brandTones = [];
      const requestFor = (paragraphId, text) => ({ schemaVersion: 1, editorId: this.editorId, paragraphId, revision,
        locale: "en-US", text, preferencesVersion: 1 });
      let supportsEnglishConsistency = true;
      const analyze = async request => {
        const result = await this.analyze(request);
        if (!RESULT_KEYS.every(key => result[key] === request[key]) || !Array.isArray(result.suggestions) ||
            (request.organizationGuide && !sameGuide(request.organizationGuide, result.guide))) {
          throw new Error("Analysis no longer matches the Word snapshot");
        }
        return result;
      };
      for (const { id, paragraph, text, deleted } of scope.paragraphs) {
        if (!current()) break;
        const displayText = maskFields(text);
        const request = { ...requestFor(id, displayText), languageMode: "auto" };
        if (guide) request.organizationGuide = guide;
        const result = await analyze(request);
        if (result.guide?.brandTone && !deleted) {
          brandTones.push({ paragraph: Number(id) + 1, feedback: result.guide.brandTone });
        }
        supportsEnglishConsistency &&= !result.language || result.language === "en" || result.language === "und";
        const seen = new Set();
        for (const suggestion of result.suggestions) {
          if (!validSpan(displayText, suggestion) || seen.has(suggestion.occurrenceId) ||
              includesDeletion(deleted, suggestion.start, suggestion.end)) continue;
          // Keep the sentence context for agreement and casing, but never
          // suggest an edit that crosses either edge of the selection.
          if (scope.passage && (!LOCAL_CATEGORIES.has(suggestion.category) ||
              suggestion.start < scope.passage.start || suggestion.end > scope.passage.end)) continue;
          const replacements = usableReplacements(suggestion);
          if (replacements.length) {
            seen.add(suggestion.occurrenceId);
            items.push({ ...suggestion, replacements, key: `${id}:${suggestion.occurrenceId}`, paragraph, text, displayText,
              paragraphNumber: scope.page ? Number(id) + 1 : undefined });
          }
        }
      }
      const groups = new Map();
      if (scope.mode === "document" && current() && scope.paragraphs.length && supportsEnglishConsistency) {
        let position = 0;
        const ranges = scope.paragraphs.map(item => {
          const range = { ...item, start: position, end: position + item.text.length };
          position = range.end + 1;
          return range;
        });
        const text = ranges.map(range => maskFields(range.text)).join("\n");
        const result = await analyze({ ...requestFor("document-consistency", text), consistencyOnly: true });
        const seen = new Set();
        for (const suggestion of result.suggestions) {
          if (suggestion?.category !== "consistency" || !Object.hasOwn(CONSISTENCY_LABELS, suggestion.ruleId) ||
            !validSpan(text, suggestion) || seen.has(suggestion.occurrenceId)) continue;
          const label = CONSISTENCY_LABELS[suggestion.ruleId];
          const range = ranges.find(range => suggestion.start >= range.start && suggestion.end <= range.end);
          const [replacement] = usableReplacements(suggestion);
          if (!range || replacement === undefined ||
              includesDeletion(range.deleted, suggestion.start - range.start, suggestion.end - range.start)) continue;
          seen.add(suggestion.occurrenceId);
          const item = { ...suggestion, start: suggestion.start - range.start, end: suggestion.end - range.start,
            key: suggestion.occurrenceId, paragraph: range.paragraph, paragraphNumber: Number(range.id) + 1,
            text: range.text, replacement };
          if (!groups.has(suggestion.ruleId)) groups.set(suggestion.ruleId, {
            key: suggestion.ruleId, label, explanation: suggestion.explanation, changes: [],
          });
          groups.get(suggestion.ruleId).changes.push(item);
        }
      }
      if (current()) {
        const annotationState = scope.passage ? "preview" : await this.adapter.annotate(scope, items, current);
        if (current()) {
          const consistency = [...groups.values()].filter(group => group.changes.length <= MAX_GROUP_CHANGES);
          Object.assign(scope, { revision, items, annotationState, consistency, brandTones, guide, dismissed: [],
            oversizedGroups: groups.size - consistency.length });
          this.#scope = scope;
          return scope;
        }
      }
    } finally {
      if (this.#scope !== scope) await this.adapter.release(scope);
    }
    return null;
  }

  get lastDismissal() {
    return this.scope?.dismissed.at(-1);
  }

  get preview() {
    const scope = this.scope;
    if (!scope?.passage || !scope.items.length || scope.items.length > MAX_GROUP_CHANGES) return null;
    const { original, start, end } = scope.passage;
    const changes = scope.items.map(item => ({ ...item, replacement: item.replacements[item.selectedAlternative ?? 0] }))
      .sort((a, b) => a.start - b.start);
    let position = start;
    let text = "";
    for (const change of changes) {
      if (change.start < position || change.end > end || typeof change.replacement !== "string") return null;
      text += original.slice(position - start, change.start - start) + change.replacement;
      position = change.end;
    }
    text += original.slice(position - start);
    if (!text.trim() || text === original || text.length > MAX_PARAGRAPH_UNITS) return null;
    return { text, changes };
  }

  async acceptPreview(passage, hasFocus) {
    const scope = this.scope;
    const current = () => this.scope === scope && hasFocus();
    if (!passage || scope?.passage !== passage || !current() || scope.restoring || this.#claimed.has(passage)) return "stale";
    const preview = this.preview;
    if (!preview) return "unavailable";
    this.#claimed.add(passage);
    return this.#finishEdit(scope, passage, await this.adapter.editGroup(preview.changes, scope, current));
  }

  async restore(dismissal, hasFocus, all = false) {
    const scope = this.scope;
    const current = () => this.scope === scope && hasFocus();
    if (!scope || scope.restoring || this.#claimed.has(scope.passage) ||
        !dismissal || this.lastDismissal !== dismissal || !current()) return "stale";
    const undo = all ? scope.dismissed.slice().reverse() : [dismissal];
    const marks = undo.filter(entry => entry.annotated).map(entry => entry.item);
    // Preserve history and claims until Word confirms the marks or falls
    // back to the list. A new review must never inherit these changes.
    scope.restoring = true;
    try {
      let state = scope.annotationState;
      if (marks.length) {
        state = await this.adapter.annotate(scope, marks, current);
        if (!current() || this.lastDismissal !== dismissal) {
          for (const item of marks) await this.adapter.removeAnnotations(scope, item);
          return "stale";
        }
      }
      for (const { group, item, index } of undo) {
        const entries = group ? scope.consistency : scope.items;
        entries.splice(index, 0, item);
        this.#claimed.delete(item.key);
      }
      scope.dismissed.length -= undo.length;
      scope.annotationState = scope.passage || state === "unavailable" ? state :
        scope.annotations.size === scope.items.length ? "available" : "partial";
      return "restored";
    } finally {
      scope.restoring = false;
    }
  }

  choose(item, index) {
    if (!this.scope?.items.includes(item) || this.#claimed.has(this.scope.passage) || this.#claimed.has(item.key) ||
        !Number.isInteger(index) || index < 0 || index >= item.replacements.length) return false;
    item.selectedAlternative = index;
    return true;
  }

  async act(item, action, hasFocus, alternative = item.selectedAlternative ?? 0) {
    const scope = this.scope;
    const isCurrent = () => scope && this.scope === scope && hasFocus();
    if (!isCurrent() || scope.restoring || !scope.items.includes(item) || this.#claimed.has(item.key)) return "stale";
    if (scope.passage && (action !== "dismiss" || this.#claimed.has(scope.passage))) return "unavailable";
    if (action === "select") return this.adapter.edit(item, isCurrent, "select");

    if (action !== "dismiss" && (action !== "replace" || !this.choose(item, alternative))) return "unavailable";
    this.#claimed.add(item.key);
    if (action === "dismiss") {
      const index = scope.items.indexOf(item);
      const annotated = [...scope.annotations.values()].includes(item);
      if (annotated) await this.adapter.removeAnnotations(scope, item);
      if (this.scope !== scope) return "stale";
      scope.items = scope.items.filter(entry => entry !== item);
      scope.dismissed.push({ item, index, annotated, group: false });
      return "dismissed";
    }

    const replacement = item.replacements[alternative];
    const outcome = await this.adapter.edit({ ...item, replacement }, isCurrent);
    return this.#finishEdit(scope, item.key, outcome);
  }

  async actOnConsistency(group, action, hasFocus) {
    const scope = this.scope;
    const isCurrent = () => scope && this.scope === scope && hasFocus();
    if (!isCurrent() || scope.restoring || !scope.consistency.includes(group) || this.#claimed.has(group.key)) return "stale";
    if (action !== "dismiss" && action !== "replace") return "unavailable";
    this.#claimed.add(group.key);
    if (action === "dismiss") {
      scope.dismissed.push({ item: group, index: scope.consistency.indexOf(group), group: true });
      scope.consistency = scope.consistency.filter(entry => entry !== group);
      return "dismissed";
    }
    const result = await this.adapter.editGroup(group.changes, scope, isCurrent);
    return this.#finishEdit(scope, group.key, result);
  }

  #finishEdit(scope, key, outcome) {
    // A new review owns its own claims, even when its occurrence keys are identical.
    if (this.scope === scope) {
      if (outcome === "readonly" || outcome === "structured") this.#claimed.delete(key);
      // Word may have received the edit even when the response was lost.
      else this.invalidate();
    }
    return outcome;
  }

  annotationClicked(id) {
    return this.scope?.annotations.get(id);
  }

  annotationsRemoved(ids) {
    for (const id of ids) this.#scope?.annotations.delete(id);
  }
}

function usableReplacements({ replacements, original }) {
  return Array.isArray(replacements) ? [...new Set(replacements.filter(value =>
    typeof value === "string" && value.length <= MAX_PARAGRAPH_UNITS &&
    value !== original && !/[\p{Cc}\p{Cs}\u2028\u2029]/u.test(value)))] : [];
}

function includesDeletion(deleted, start, end) {
  return deleted && start < deleted.end && end > deleted.start;
}

function validSpan(text, suggestion) {
  if (!suggestion) return false;
  const { start, end, original, category, occurrenceId } = suggestion;
  return typeof occurrenceId === "string" && occurrenceId.length > 0 &&
    typeof category === "string" && category.length > 0 && Number.isInteger(start) && Number.isInteger(end) && start >= 0 && end > start && end <= text.length &&
    text.slice(start, end) === original && !/[\p{Cs}\ufffc]/u.test(original);
}
