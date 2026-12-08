const SETTING = "typeon.authorship.v1";
const LIMIT = 200;
const ACTIONS = {
  stopped: { start: "active", delete: "stopped" },
  active: { pause: "paused", stop: "stopped" },
  paused: { resume: "active", stop: "stopped" },
};
const ORIGINS = new Set(["proofreading", "generative"]);

export function wordHistoryStore(settings) {
  return {
    load: () => settings.get(SETTING),
    async save(history) {
      if (history) settings.set(SETTING, history);
      else settings.remove(SETTING);
      await new Promise((resolve, reject) => settings.saveAsync({ overwriteIfStale: false }, result => {
        if (result.status === "succeeded") resolve();
        else reject(new Error("Word could not save Authorship history."));
      }));
    },
  };
}

// A timeline records observations and tracking gaps. Paragraph IDs and spans are session-relative.
// No draft text or clipboard content goes into the document settings.
export class Authorship {
  #history;
  #phase = "stopped";
  #generation = 0;
  #tail = Promise.resolve();
  #timer;
  #failure = false;
  #session;

  constructor(store, notify = () => {}, now = () => new Date().toISOString(), id = () => crypto.randomUUID(),
    permitted = () => true) {
    this.store = store;
    this.notify = notify;
    this.now = now;
    this.id = id;
    this.permitted = permitted;
    this.#session = id();
    const saved = store.load();
    if (saved) {
      if (saved.version !== 1 || !Array.isArray(saved.entries) || !Object.hasOwn(ACTIONS, saved.phase)) {
        this.#failure = true;
      } else {
        this.#history = saved;
      }
    }
  }

  get view() {
    return { phase: this.#phase, failure: this.#failure, count: this.#history?.count ?? 0,
      truncated: this.#history?.truncated ?? false, entries: this.#history?.entries ?? [],
      interrupted: this.#phase === "stopped" && this.#history && this.#history.phase !== "stopped" };
  }

  async transition(action) {
    if (!this.permitted()) return false;
    const next = ACTIONS[this.#phase][action];
    if (this.#failure || !Object.hasOwn(ACTIONS[this.#phase], action) || (action === "delete" && !this.#history)) return false;
    clearTimeout(this.#timer);
    this.#timer = undefined;
    const previous = this.#history;
    this.#generation++;
    this.#phase = next;
    if (action === "delete") this.#history = undefined;
    else {
      this.#history ??= { version: 1, phase: "stopped", count: 0, entries: [], truncated: false };
      this.#history = { ...this.#history, phase: next };
      if (action === "start") this.#append(previous ? "unobserved" : "preexisting");
      else this.#append(action);
    }
    const saved = await this.#save();
    if (!saved && action === "delete") this.#history = previous;
    this.notify();
    return saved;
  }

  observeWord(event, source, paragraphIds) {
    if (!this.permitted() || this.#phase !== "active" || !["added", "changed", "deleted"].includes(event)) return;
    this.#record("unknown", { event, source: source === "Remote" ? "remote" : source === "Local" ? "local" : "unknown",
      paragraphs: Array.isArray(paragraphIds) ? paragraphIds.length : 0 });
  }

  beginOperation(kind) {
    if (!this.permitted() || this.#phase !== "active" || !ORIGINS.has(kind)) return null;
    const generation = this.#generation;
    const operation = this.id();
    return ranges => {
      if (!this.permitted() || this.#phase !== "active" || this.#generation !== generation || !ranges?.length) return;
      if (this.#history.entries.some(entry => entry.operation === operation)) return;
      this.#record(kind, { operation, ranges: ranges.map(({ paragraph, start, end, inserted }) =>
        ({ paragraph, start, end, inserted })) });
    };
  }

  suspend() {
    clearTimeout(this.#timer);
    this.#timer = undefined;
    this.#phase = "stopped";
    this.#generation++;
    this.#session = this.id();
  }

  #append(kind, detail = {}) {
    const count = this.#history.count + 1;
    const entry = { number: count, at: this.now(), session: this.#session, kind, ...detail };
    const entries = [...this.#history.entries, entry].slice(-LIMIT);
    this.#history = { ...this.#history, count, entries, truncated: count > LIMIT };
  }

  #record(kind, detail) {
    this.#append(kind, detail);
    this.notify();
    this.#timer ??= setTimeout(() => this.flush(), 300);
  }

  flush() {
    clearTimeout(this.#timer);
    this.#timer = undefined;
    return this.#save();
  }

  #save() {
    const snapshot = this.#history;
    this.#tail = this.#tail.then(async () => {
      if (this.#failure || !this.permitted()) return false;
      try {
        await this.store.save(snapshot);
        return true;
      } catch {
        this.#phase = "stopped";
        this.#generation++;
        this.#failure = true;
        this.notify();
        return false;
      }
    });
    return this.#tail;
  }
}
