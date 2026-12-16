export const PARAGRAPHS_EACH_SIDE = 2;
export const MAX_PARAGRAPH_UNITS = 4096;
export const MAX_DOCUMENT_PARAGRAPHS = 40;
const MAX_DOCUMENT_UNITS = 32_768;
const MAX_ANNOTATIONS = 24;
const WEB_READ_BATCH = 8;

// An individually verified search result can still overlap another edit.
// Validate every range against its own tracked paragraph before calling Word.
function orderedTargets(items, snapshots, write) {
  if (!Array.isArray(items) || !items.length || items.some(item => !item) || !Array.isArray(snapshots)) return null;
  const bounds = new Map();
  for (const snapshot of snapshots) {
    if (!snapshot?.paragraph || typeof snapshot.text !== "string" || bounds.has(snapshot.paragraph)) return null;
    bounds.set(snapshot.paragraph, { text: snapshot.text, limit: snapshot.text.length });
  }
  const ordered = [...items].sort((a, b) => b.start - a.start);
  for (const { paragraph, text, start, end, original, replacement } of ordered) {
    const snapshot = bounds.get(paragraph);
    if (!snapshot || text !== snapshot.text || !Number.isInteger(start) || !Number.isInteger(end) ||
        start < 0 || end <= start || end > snapshot.limit || text.slice(start, end) !== original ||
        /[\0\p{Cs}]/u.test(original)) return null;
    if (write && (typeof replacement !== "string" || replacement === original ||
        /[\0\r\n\u0007\u2028\u2029\p{Cs}]/u.test(replacement))) return null;
    snapshot.limit = start;
  }
  return ordered;
}

function wholeParagraphDeletion(text, revisions) {
  if (revisions?.items.length !== 2) return null;
  const added = revisions.items.find(change => change.type === "Added")?.text;
  const deleted = revisions.items.find(change => change.type === "Deleted")?.text;
  if (!added || !deleted) return null;
  if (text === added + deleted) return { start: added.length, end: text.length };
  if (text === deleted + added) return { start: 0, end: deleted.length };
  return null;
}

// Verify containment before asking for selection text. A selection ending in
// the paragraph mark is valid, but the mark must never be part of an edit.
async function capturePassage(context, paragraph, selection, isCurrent) {
  const whole = paragraph.getRange("Whole");
  const contained = whole.expandTo(selection).compareLocationWith(whole);
  await context.sync();
  if (!isCurrent() || contained.value !== "Equal") return null;

  const range = paragraph.getRange("Content");
  range.load("text");
  selection.load("text");
  const reviewed = range.getReviewedText("Current");
  const prefix = range.getRange("Start").expandTo(selection.getRange("Start")).getReviewedText("Current");
  await context.sync();
  if (!isCurrent()) return null;
  const text = reviewed.value;
  const selected = selection.text.length > 0;
  const start = selected ? prefix.value.length : 0;
  const original = selected ? selection.text.replace(/\r$/, "") : text;
  const end = start + original.length;
  if (text !== range.text || text.length > MAX_PARAGRAPH_UNITS || !original.trim() ||
      !text.startsWith(prefix.value) || text.slice(start, end) !== original ||
      /[\r\n\u0007\u2028\u2029\p{Cs}]/u.test(original)) return null;
  paragraph.track();
  selection.track();
  await context.sync();
  return { mode: "improve", paragraphs: [{ id: "0", paragraph, text }], skipped: 0,
    passage: { start, end, selected, original, selection }, annotations: new Map() };
}

export class WordAdapter {
  constructor(word, annotationsSupported, trackedChangesSupported = false, authorship = null, sensitivity = null, web = null,
    canWrite = () => !web || web.canWrite(), protection = null) {
    this.word = word;
    this.annotationsSupported = !web && annotationsSupported;
    this.trackedChangesSupported = trackedChangesSupported;
    this.authorship = authorship;
    this.sensitivity = sensitivity;
    this.web = web;
    this.protection = protection;
    this.canWrite = () => !protection?.blocked && canWrite();
  }

  readProtection(document) {
    if (!this.protection) return;
    this.protection.blocked = !["NoProtection", "AllowOnlyRevisions"].includes(document.protectionType);
  }

  async refreshProtection(current) {
    const valid = this.guard(current);
    if (!this.protection || !valid()) return;
    await this.word.run(async context => {
      if (!valid()) return;
      context.document.load("protectionType");
      await context.sync();
      if (valid()) this.readProtection(context.document);
    });
  }

  guard(current) {
    const signal = this.sensitivity?.signal;
    return () => current() && (!this.web || this.web.isCurrent()) &&
      (!this.sensitivity || this.sensitivity.current(signal));
  }

  readParagraph(range) {
    const read = range.getReviewedText("Current");
    const revisions = this.trackedChangesSupported ? range.getTrackedChanges() : null;
    revisions?.load("items/type,items/text");
    return { read, revisions };
  }

  async capture(isCurrent, mode = "cursor", offset = 0) {
    isCurrent = this.guard(isCurrent);
    if (!isCurrent()) return null;
    return this.word.run(async context => {
      if (this.protection) context.document.load("protectionType");
      if (mode === "document") {
        if (this.web) return this.captureWebSection(context, isCurrent, offset);
        const scope = await this.captureDocument(context, isCurrent);
        if (scope && isCurrent()) this.readProtection(context.document);
        return scope;
      }
      const selection = context.document.getSelection();
      const current = selection.paragraphs.getFirstOrNullObject();
      current.load("isNullObject");
      await context.sync();
      if (current.isNullObject || !isCurrent()) return null;
      this.readProtection(context.document);

      current.parentBody.load("type");
      await context.sync();
      if (current.parentBody.type !== "MainDoc" || !isCurrent()) return null;
      if (mode === "improve") return capturePassage(context, current, selection, isCurrent);

      const currentRange = current.getRange("Content");
      const before = [];
      const after = [];
      let previous = current;
      let next = current;
      for (let index = 0; index < PARAGRAPHS_EACH_SIDE; index++) {
        previous = previous?.getPreviousOrNullObject();
        next = next?.getNextOrNullObject();
        if (!previous && !next) break;
        previous?.load("isNullObject");
        next?.load("isNullObject");
        await context.sync();
        if (!isCurrent()) return null;
        if (previous?.isNullObject) previous = null;
        if (next?.isNullObject) next = null;
        if (previous) before.unshift(previous);
        if (next) after.push(next);
      }

      const paragraphs = [...before, current, ...after].map((paragraph, index) => {
        const range = paragraph === current ? currentRange : paragraph.getRange("Content");
        return { id: String(index), paragraph, ...this.readParagraph(range) };
      });
      await context.sync();
      if (!isCurrent()) return null;

      const bounded = paragraphs.filter(item => item.read.value.length <= MAX_PARAGRAPH_UNITS);
      for (const { paragraph } of bounded) paragraph.track();
      await context.sync();
      return {
        mode,
        paragraphs: bounded.map(({ id, paragraph, read, revisions }) => ({ id, paragraph, text: read.value,
          deleted: wholeParagraphDeletion(read.value, revisions) })),
        skipped: paragraphs.length - bounded.length,
        annotations: new Map(),
      };
    });
  }

  async captureWebSection(context, isCurrent, start) {
    if (!Number.isSafeInteger(start) || start < 0) return null;
    const collection = context.document.body.paragraphs;
    // Load paragraph handles first so paging and the lookahead do not request body text.
    collection.load({ styleBuiltIn: true, $skip: start, $top: MAX_DOCUMENT_PARAGRAPHS + 1 });
    await context.sync();
    if (!isCurrent()) return null;
    if (collection.items.length > MAX_DOCUMENT_PARAGRAPHS + 1)
      throw new Error("Word did not limit the paragraph collection");

    const candidates = collection.items.slice(0, MAX_DOCUMENT_PARAGRAPHS);
    const paragraphs = [];
    let scanned = 0;
    let skipped = 0;
    let units = 0;
    for (let index = 0; index < candidates.length && scanned === index; index += WEB_READ_BATCH) {
      const batch = candidates.slice(index, index + WEB_READ_BATCH).map(paragraph => ({
        paragraph, ...this.readParagraph(paragraph.getRange("Content")),
      }));
      await context.sync();
      if (!isCurrent()) return null;
      for (const { paragraph, read, revisions } of batch) {
        const text = read.value;
        if (text.length > MAX_PARAGRAPH_UNITS) {
          skipped++;
          scanned++;
          continue;
        }
        const cost = text.length + (paragraphs.length ? 1 : 0);
        if (units + cost > MAX_DOCUMENT_UNITS) break;
        paragraphs.push({ id: String(start + scanned), paragraph, text, deleted: wholeParagraphDeletion(text, revisions) });
        units += cost;
        scanned++;
      }
    }
    const next = scanned < collection.items.length ? start + scanned : null;
    if (paragraphs.length) {
      collection.track();
      for (const { paragraph } of paragraphs) paragraph.track();
      await context.sync();
    }
    return { mode: "document", paragraphs, skipped, scanned, truncated: next !== null,
      page: { start, next }, collection: paragraphs.length ? collection : null, annotations: new Map() };
  }

  async captureBodySnapshot(isCurrent) {
    isCurrent = this.guard(isCurrent);
    if (!isCurrent()) return null;
    return this.word.run(context => this.captureDocument(context, isCurrent, false));
  }

  async captureDocument(context, isCurrent, track = true) {
    let paragraph = context.document.body.paragraphs.getFirstOrNullObject();
    const paragraphs = [];
    let reviewedUnits = 0;
    let skipped = 0;
    let scanned = 0;
    let truncated = false;
    while (isCurrent()) {
      paragraph.load("isNullObject");
      await context.sync();
      if (!isCurrent()) return null;
      if (paragraph.isNullObject) break;
      if (scanned === MAX_DOCUMENT_PARAGRAPHS) {
        truncated = true;
        break;
      }
      const { read, revisions } = this.readParagraph(paragraph.getRange("Content"));
      await context.sync();
      if (!isCurrent()) return null;
      const text = read.value;
      if (text.length > MAX_PARAGRAPH_UNITS) {
        skipped++;
      } else {
        if (reviewedUnits + text.length + (paragraphs.length ? 1 : 0) > MAX_DOCUMENT_UNITS) {
          truncated = true;
          break;
        }
        reviewedUnits += text.length + (paragraphs.length ? 1 : 0);
        paragraphs.push({ id: String(scanned), paragraph, text, deleted: wholeParagraphDeletion(text, revisions) });
      }
      scanned++;
      paragraph = paragraph.getNextOrNullObject();
    }
    if (!isCurrent()) return null;
    if (!track) {
      // Keep the original snapshot offsets while excluding verified deleted runs.
      return { paragraphs: paragraphs.map(({ id, text, deleted }) => ({ id, text, deleted })),
        skipped, scanned, truncated };
    }
    for (const item of paragraphs) item.paragraph.track();
    await context.sync();
    return { mode: "document", paragraphs, skipped, scanned, truncated, annotations: new Map() };
  }

  async edit(item, isCurrent, action = "replace") {
    if (!item) return "unavailable";
    return this.apply([item], isCurrent, action, [{ paragraph: item.paragraph, text: item.text }]);
  }

  async editGroup(items, scope, isCurrent) {
    return this.apply(items, isCurrent, "replace", scope?.paragraphs, "proofreading", scope?.passage);
  }

  async applyGenerated(item, isCurrent) {
    if (typeof item?.text !== "string" || !item.replacement) return "unavailable";
    return this.apply([item], isCurrent, "replace", [{ paragraph: item.paragraph, text: item.text }], "generative");
  }

  async apply(items, isCurrent, action, snapshots, origin = "proofreading", passage = null) {
    isCurrent = this.guard(isCurrent);
    if (!isCurrent()) return "stale";
    const wouldWrite = action === "replace";
    if (wouldWrite && !this.canWrite()) return "readonly";
    if (!wouldWrite && (action !== "select" || items.length !== 1)) return "unavailable";
    const ordered = orderedTargets(items, snapshots, wouldWrite);
    if (!ordered) return "unavailable";
    if (passage && (snapshots.length !== 1 || !passage.selection ||
        snapshots[0].text.slice(passage.start, passage.end) !== passage.original ||
        ordered.some(item => item.start < passage.start || item.end > passage.end))) return "unavailable";
    let dispatched = false;
    let record;
    let ranges;
    try {
      const handles = snapshots.map(item => item.paragraph);
      if (passage) handles.push(passage.selection);
      const outcome = await this.word.run(handles, async context => {
        if (!isCurrent()) return "stale";
        const paragraphs = new Map(snapshots.map(({ paragraph, text }) => [paragraph, {
          range: paragraph.getRange("Content"), expected: text, searches: new Map(),
        }]));
        const currentText = () => Array.from(paragraphs.values(), ({ range, expected }) =>
          ({ read: range.getReviewedText("Current"), expected }));
        const unchanged = reads => reads.every(({ read, expected }) => read.value === expected);
        const initial = currentText();
        await context.sync();
        if (!isCurrent() || !unchanged(initial)) return "stale";

        // Word returns every occurrence. Share the host query and its prefix
        // reads, but verify a unique exact offset for each requested edit.
        const searches = [];
        for (const item of ordered) {
          const { range, searches: byText } = paragraphs.get(item.paragraph);
          if (byText.has(item.original)) continue;
          // Word uses carets in literal search strings for control sequences.
          const matches = range.search(item.original.replaceAll("^", "^^"), { matchCase: true });
          matches.load("items");
          const search = { matches, start: range.getRange("Start") };
          byText.set(item.original, search);
          searches.push(search);
        }
        await context.sync();
        if (!isCurrent()) return "stale";
        for (const search of searches) {
          search.candidates = search.matches.items.map(range => ({
            range, original: range.getReviewedText("Current"),
            prefix: search.start.expandTo(range.getRange("End")).getReviewedText("Current"),
          }));
        }
        await context.sync();
        if (!isCurrent()) return "stale";

        const targets = [];
        for (const item of ordered) {
          const { start, candidates } = paragraphs.get(item.paragraph).searches.get(item.original);
          const expected = item.text.slice(0, item.end);
          const exact = candidates.filter(({ prefix, original }) => original.value === item.original && prefix.value === expected);
          if (exact.length !== 1) return "unavailable";
          const target = exact[0].range;
          targets.push({ item, target, expected, original: target.getReviewedText("Current"),
            prefix: start.expandTo(target.getRange("End")).getReviewedText("Current") });
        }
        const final = currentText();
        if (wouldWrite && this.protection) context.document.load("protectionType");
        const location = passage?.selection.compareLocationWith(context.document.getSelection());
        const protectedRanges = [];
        if (wouldWrite && (this.web || passage)) {
          for (const { target } of targets)
            protectedRanges.push(target.parentContentControlOrNullObject, target.contentControls.getFirstOrNullObject());
          for (const paragraph of new Set(items.map(item => item.paragraph)))
            protectedRanges.push(paragraphs.get(paragraph).range.fields.getFirstOrNullObject());
        }
        for (const range of protectedRanges) range.load("isNullObject");
        if (action === "replace") {
          record = this.authorship?.beginOperation(origin);
          if (record) new Set(items.map(item => item.paragraph)).forEach(paragraph => paragraph.load("uniqueLocalId"));
        }
        await context.sync();
        if (!isCurrent() || (passage && location.value !== "Equal") || !unchanged(final) || targets.some(({ prefix, original, expected, item }) =>
          prefix.value !== expected || original.value !== item.original)) return "stale";

        if (wouldWrite) this.readProtection(context.document);
        if (wouldWrite && !this.canWrite()) return "readonly";
        if (protectedRanges.some(range => !range.isNullObject)) return "structured";
        if (action === "select") {
          const { target, item } = targets[0];
          target.select("Select");
          await context.sync();
          if (!isCurrent()) return "stale";
          // Identical words can occur more than once in the same paragraph.
          const selection = context.document.getSelection();
          const position = target.compareLocationWith(selection);
          const text = target.getReviewedText("Current");
          const latest = currentText();
          await context.sync();
          return isCurrent() && position.value === "Equal" && text.value === item.original &&
            unchanged(latest) ? "selected" : "stale";
        }

        // Only resolved, non-overlapping ranges are replaced. Work right to left in each paragraph.
        if (record) ranges = items.map(item => ({ paragraph: item.paragraph.uniqueLocalId,
          start: item.start, end: item.end, inserted: item.replacement.length }));
        const changed = new Map();
        for (const { item, target } of targets) {
          const current = paragraphs.get(item.paragraph);
          current.expected = current.expected.slice(0, item.start) + item.replacement + current.expected.slice(item.end);
          const inserted = target.insertText(item.replacement, "Replace");
          changed.set(item.paragraph, item.start === 0 && item.end === item.text.length
            ? { inserted, original: item.original } : null);
        }
        dispatched = true;
        await context.sync();
        const confirmed = [...changed].map(([paragraph, whole]) => {
          const updated = whole ? whole.inserted.paragraphs.getFirst() : paragraph;
          const range = updated.getRange("Content");
          return { range, read: range.getReviewedText("Current"), expected: paragraphs.get(paragraph).expected,
            insertion: whole?.inserted.getReviewedText("Current"), original: whole?.original };
        });
        await context.sync();
        const mismatches = confirmed.filter(({ read, expected }) => read.value !== expected);
        if (!mismatches.length) return "applied";
        // Some Word builds include the pending deleted run in a whole-paragraph Current read.
        // Require both the exact inserted text and a tracked deletion of the original text.
        if (!this.trackedChangesSupported || mismatches.some(({ read, expected, insertion, original }) =>
          insertion?.value !== expected || (read.value !== expected + original && read.value !== original + expected))) {
          return "unconfirmed";
        }
        const tracked = mismatches.map(({ range, original }) => {
          const changes = range.getTrackedChanges();
          changes.load("items/type,items/text");
          return { changes, original };
        });
        await context.sync();
        return tracked.every(({ changes, original }) => changes.items.some(change =>
          change.type === "Deleted" && change.text === original)) ? "applied" : "unconfirmed";
      });
      if (outcome === "applied") record?.(ranges);
      return outcome;
    } catch (error) {
      // Older desktop Word reports a generic insert failure on protected text.
      // A batch may have partially applied, so never offer a blind retry.
      if (dispatched && error?.debugInfo?.errorLocation === "Range.insertText" &&
          ["GeneralException", "AccessDenied"].includes(error.code)) return "insertFailed";
      return dispatched ? "unconfirmed" : "unavailable";
    }
  }

  async annotate(scope, items, isCurrent) {
    isCurrent = this.guard(isCurrent);
    if (!isCurrent()) return "unavailable";
    if (!this.annotationsSupported || !this.canWrite()) return "unavailable";
    if (!items.length) return "available";
    try {
      const byParagraph = new Map();
      for (const item of items) {
        let group = byParagraph.get(item.paragraph);
        if (!group) byParagraph.set(item.paragraph, group = []);
        if (group.length < MAX_ANNOTATIONS) group.push(item);
      }
      let confirmed = 0;
      for (const { paragraph } of scope.paragraphs) {
        if (!isCurrent() || scope.annotations.size >= MAX_ANNOTATIONS) break;
        const group = byParagraph.get(paragraph)?.slice(0, MAX_ANNOTATIONS - scope.annotations.size);
        if (!group?.length) continue;
        await this.word.run(paragraph, async context => {
          const range = paragraph.getRange("Content");
          range.load("text");
          const reviewed = range.getReviewedText("Current");
          if (this.protection) context.document.load("protectionType");
          await context.sync();
          if (isCurrent()) this.readProtection(context.document);
          // The inline offsets are only safe when the displayed and backing text agree.
          if (!isCurrent() || !this.canWrite() || range.text !== group[0].text || reviewed.value !== group[0].text) return;

          const result = paragraph.insertAnnotations({ critiques: group.map(item => ({
            colorScheme: this.word.CritiqueColorScheme.red,
            start: item.start,
            length: item.end - item.start,
          })) });
          await context.sync();
          const ids = Array.isArray(result.value) ? result.value : [];
          const valid = ids.length <= group.length && new Set(ids).size === ids.length &&
            ids.every(id => typeof id === "string" && id && !scope.annotations.has(id));
          if (valid) ids.forEach((id, index) => scope.annotations.set(id, group[index]));
          if (!valid || ids.length !== group.length) throw new Error("Word didn’t confirm all annotations");
          confirmed += ids.length;
        });
      }
      return confirmed === items.length ? "available" : "partial";
    } catch {
      this.annotationsSupported = false;
      await this.removeAnnotations(scope);
      return "unavailable";
    }
  }

  async removeAnnotations(scope, selected) {
    const groups = new Map();
    for (const [id, item] of scope.annotations) {
      if (selected && item !== selected) continue;
      let targets = groups.get(item.paragraph);
      if (!targets) groups.set(item.paragraph, targets = new Map());
      targets.set(id, item);
    }
    if (!groups.size) return;

    // Load each paragraph once, then delete only IDs that still belong to
    // this review and that paragraph. Other add-ins share the collection.
    const remove = paragraphs => this.word.run(paragraphs.length === 1 ? paragraphs[0] : paragraphs, async context => {
      const collections = paragraphs.map(paragraph => {
        const annotations = paragraph.getAnnotations();
        annotations.load("items/id");
        return { annotations, targets: groups.get(paragraph) };
      });
      await context.sync();
      let changed = false;
      for (const { annotations, targets } of collections) {
        for (const annotation of annotations.items) {
          const item = targets.get(annotation.id);
          if (item && scope.annotations.get(annotation.id) === item) {
            annotation.delete();
            changed = true;
          }
        }
      }
      if (changed) await context.sync();
    });
    try {
      await remove([...groups.keys()]);
    } catch {
      // A deleted paragraph can invalidate the batch. Re-read the surviving
      // collections separately so a lost reply never causes a blind delete.
      if (groups.size > 1) {
        for (const paragraph of groups.keys()) {
          try { await remove([paragraph]); } catch { /* Paragraph or document closed. */ }
        }
      }
    } finally {
      for (const targets of groups.values()) {
        for (const [id, item] of targets) if (scope.annotations.get(id) === item) scope.annotations.delete(id);
      }
    }
  }

  async release(scope) {
    await this.removeAnnotations(scope);
    if (!scope.paragraphs.length) return;
    try {
      await this.word.run(scope.paragraphs[0].paragraph, async context => {
        for (const { paragraph } of scope.paragraphs) paragraph.untrack();
        scope.passage?.selection.untrack();
        scope.collection?.untrack();
        await context.sync();
      });
    } catch {
      // A closed document has already reclaimed its tracked objects.
    }
  }

  async listen({ changed, clicked, removed, contentChanged }) {
    const office = globalThis.Office;
    office.context.document.addHandlerAsync(office.EventType.DocumentSelectionChanged, changed);
    if (contentChanged && this.trackedChangesSupported) {
      try { await this.listenForParagraphChanges(contentChanged); }
      catch { /* Exact range and paragraph checks still guard each action. */ }
    }
    if (!this.annotationsSupported) return;
    try {
      await this.word.run(async context => {
        context.document.onAnnotationClicked.add(({ id }) => clicked(id));
        context.document.onAnnotationRemoved.add(({ ids }) => removed(ids));
        await context.sync();
      });
    } catch {
      this.annotationsSupported = false;
    }
  }

  async listenForAuthorship() {
    if (!this.authorship) return;
    await this.listenForParagraphChanges((kind, { source, uniqueLocalIds }) =>
      this.authorship.observeWord(kind, source, uniqueLocalIds));
  }

  async listenForParagraphChanges(callback) {
    await this.word.run(async context => {
      const doc = context.document;
      for (const [kind, event] of [["added", doc.onParagraphAdded], ["changed", doc.onParagraphChanged],
        ["deleted", doc.onParagraphDeleted]]) {
        event.add(args => callback(kind, args));
      }
      await context.sync();
    });
  }
}
