import { sameGuide } from "./guide-pane.mjs";

const RESULT_KEYS = ["schemaVersion", "editorId", "paragraphId", "revision", "preferencesVersion"];
const MAX_GROUP_CHANGES = 48;

export const CONSISTENCY_LABELS = {
  "consistency.date-style": "Date format",
  "consistency.quotation-marks": "Quotation marks",
  "consistency.email-hyphenation": "Email spelling",
};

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
        const request = { ...requestFor(id, text), languageMode: "auto" };
        if (guide) request.organizationGuide = guide;
        const result = await analyze(request);
        if (result.guide?.brandTone && !deleted) {
          brandTones.push({ paragraph: Number(id) + 1, feedback: result.guide.brandTone });
        }
        supportsEnglishConsistency &&= !result.language || result.language === "en" || result.language === "und";
        for (const suggestion of result.suggestions) {
          const replacements = usableReplacements(suggestion);
          if (validSpan(text, suggestion) && replacements.length && !includesDeletion(deleted, suggestion.start, suggestion.end)) {
            items.push({ ...suggestion, replacements, key: `${id}:${suggestion.occurrenceId}`, paragraph, text,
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
        const text = ranges.map(range => range.text).join("\n");
        const result = await analyze({ ...requestFor("document-consistency", text), consistencyOnly: true });
        for (const suggestion of result.suggestions) {
          const label = CONSISTENCY_LABELS[suggestion.ruleId];
          if (suggestion.category !== "consistency" || !Object.hasOwn(CONSISTENCY_LABELS, suggestion.ruleId) ||
            !validSpan(text, suggestion)) continue;
          const range = ranges.find(range => suggestion.start >= range.start && suggestion.end <= range.end);
          const [replacement] = usableReplacements(suggestion);
          if (!range || replacement === undefined ||
              includesDeletion(range.deleted, suggestion.start - range.start, suggestion.end - range.start)) continue;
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
        const annotationState = await this.adapter.annotate(scope, items, current);
        if (current()) {
          const consistency = [...groups.values()].filter(group => group.changes.length <= MAX_GROUP_CHANGES);
          Object.assign(scope, { revision, items, annotationState, consistency, brandTones, guide,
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

  async act(item, action, hasFocus, alternative = 0) {
    const scope = this.scope;
    const isCurrent = () => scope && this.scope === scope && hasFocus();
    if (!isCurrent() || !scope.items.includes(item) || this.#claimed.has(item.key)) return "stale";
    if (action === "select") return this.adapter.edit(item, isCurrent, "select");

    this.#claimed.add(item.key);
    if (action === "dismiss") {
      scope.items = scope.items.filter(entry => entry !== item);
      await this.adapter.removeAnnotations(scope, item);
      return "dismissed";
    }

    const replacement = item.replacements[alternative];
    if (replacement === undefined) return "unavailable";
    const outcome = await this.adapter.edit({ ...item, replacement }, isCurrent);
    if (outcome === "readonly" || outcome === "structured") {
      this.#claimed.delete(item.key);
      return outcome;
    }
    // A request may have reached Word even when the response was lost. Refresh before offering another edit.
    this.invalidate();
    return outcome;
  }

  async actOnConsistency(group, action, hasFocus) {
    const scope = this.scope;
    const isCurrent = () => scope && this.scope === scope && hasFocus();
    if (!isCurrent() || !scope.consistency.includes(group) || this.#claimed.has(group.key)) return "stale";
    this.#claimed.add(group.key);
    if (action === "dismiss") {
      scope.consistency = scope.consistency.filter(entry => entry !== group);
      return "dismissed";
    }
    const result = await this.adapter.editGroup(group.changes, scope, isCurrent);
    if (result === "readonly" || result === "structured") {
      this.#claimed.delete(group.key);
      return result;
    }
    this.invalidate();
    return result;
  }

  annotationClicked(id) {
    return this.scope?.annotations.get(id);
  }

  annotationsRemoved(ids) {
    for (const id of ids) this.#scope?.annotations.delete(id);
  }
}

function usableReplacements({ replacements, original }) {
  return Array.isArray(replacements) ? replacements.filter(value => typeof value === "string" && value !== original) : [];
}

function includesDeletion(deleted, start, end) {
  return deleted && start < deleted.end && end > deleted.start;
}

function validSpan(text, { start, end, original }) {
  return Number.isInteger(start) && Number.isInteger(end) && start >= 0 && end > start && end <= text.length &&
    text.slice(start, end) === original;
}
