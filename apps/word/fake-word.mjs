// Shared in-memory Word host for isolated adapter and packaged checker tests.
export class FakeWord {
  reads = [];
  searches = [];
  tracked = new Set();
  trackedSelections = new Set();
  trackedCollections = new Set();
  history = [];
  pending = [];
  annotations = new Map();
  nextAnnotation = 0;
  CritiqueColorScheme = { red: "Red" };
  syncs = 0;
  protectionType = "NoProtection";

  constructor(lines, cursor = 0, trackChanges = false) {
    this.lines = lines;
    this.cursor = cursor;
    this.trackChanges = trackChanges;
  }

  async run(object, callback = object) {
    const paragraphs = {
      getFirstOrNullObject: () => this.paragraph(0),
      load: ({ $skip, $top }) => {
        paragraphs.items = this.lines.slice($skip, $skip + $top).map((_, index) => this.paragraph($skip + index));
      },
      track: () => this.trackedCollections.add(paragraphs),
      untrack: () => this.trackedCollections.delete(paragraphs),
    };
    const host = this;
    return callback({
      document: {
        load(key) {
          if (key !== "protectionType") throw new Error("Unexpected document property");
          host.pending.push(() => { this.protectionType = host.protectionType; });
        },
        body: { paragraphs },
        getSelection: () => {
          const { index, start, end } = this.selection ?? { index: this.cursor, start: 0, end: 0 };
          const range = this.range(index, start, end);
          range.track = () => this.trackedSelections.add(range);
          range.untrack = () => this.trackedSelections.delete(range);
          range.paragraphs = { getFirstOrNullObject: () => this.paragraph(index) };
          return range;
        },
      },
      sync: async () => {
        this.syncs++;
        this.onSync?.();
        for (const operation of this.pending.splice(0)) operation();
      },
    });
  }

  paragraph(index) {
    return {
      uniqueLocalId: `paragraph-${index}`,
      load() {},
      isNullObject: index < 0 || index >= this.lines.length,
      parentBody: { type: "MainDoc", load() {} },
      getPreviousOrNullObject: () => this.paragraph(index - 1),
      getNextOrNullObject: () => this.paragraph(index + 1),
      getRange: location => {
        const range = this.range(index, 0, location === "Whole" ? this.lines[index].length + 1 : undefined);
        const change = this.reportDeletedText && this.history.findLast(edit => edit.index === index && edit.tracking);
        if (change) {
          range.getReviewedText = () => ({ value: this.lines[index] + change.oldText });
        }
        range.getTrackedChanges = () => ({ load() {}, items: !change || this.hideTrackedDeletion ? [] : [
          { type: "Added", text: this.lines[index] }, { type: "Deleted", text: change.oldText },
        ] });
        return range;
      },
      track: () => this.tracked.add(index),
      untrack: () => this.tracked.delete(index),
      insertAnnotations: ({ critiques }) => {
        if (this.denyAnnotations) throw new Error("No annotation service");
        const ids = critiques.map(() => `own-${this.nextAnnotation++}`);
        ids.forEach(id => this.annotations.set(id, index));
        return { value: ids };
      },
      getAnnotations: () => ({ load() {}, items: [...this.annotations].filter(([, i]) => i === index)
        .map(([id]) => ({ id, delete: () => this.annotations.delete(id) })) }),
    };
  }

  range(index, start = 0, end) {
    const host = this;
    const text = () => (end > host.lines[index].length ? host.lines[index] + "\r" : host.lines[index]).slice(start, end);
    const control = kind => ({ isNullObject: this[kind] !== index, load() {} });
    return {
      index, start, end,
      get text() { return text(); },
      load() {},
      getReviewedText() { host.reads.push(index); return { value: text() }; },
      getRange: location => this.range(index, location === "Start" ? start : end, location === "Start" ? start : end),
      expandTo: other => this.range(index, Math.min(start, other.start), other.index === index ?
        Math.max(end ?? this.lines[index].length, other.end ?? this.lines[index].length) : Infinity),
      compareLocationWith: other => ({ value: other.index === index && other.start === start && other.end === end ?
        "Equal" : "Unrelated" }),
      parentContentControlOrNullObject: control("parentControlParagraph"),
      contentControls: { getFirstOrNullObject: () => control("nestedControlParagraph") },
      fields: { getFirstOrNullObject: () => ({ isNullObject: this.fieldParagraph !== index, load() {} }) },
      select: () => { this.pending.push(() => { this.selection = { index, start, end }; }); },
      search: original => {
        original = original.replaceAll("^^", "^");
        this.searches.push({ index, original });
        const items = [];
        for (let offset = text().indexOf(original); offset >= 0; offset = text().indexOf(original, offset + original.length)) {
          if (index !== this.hideSearchIndex) items.push(this.range(index, start + offset, start + offset + original.length));
        }
        return { load() {}, items };
      },
      insertText: replacement => {
        this.pending.push(() => {
          const oldText = this.lines[index];
          this.history.push({ oldText, index, tracking: this.trackChanges });
          this.lines[index] = oldText.slice(0, start) + replacement + oldText.slice(end);
        });
        return { ...this.range(index, start, start + replacement.length),
          paragraphs: { getFirst: () => this.paragraph(index) } };
      },
    };
  }
}
