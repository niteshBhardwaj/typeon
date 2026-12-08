const guid = /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i;

function labelKey(value) {
  const { siteId, id } = value ?? {};
  return typeof siteId === "string" && typeof id === "string" && guid.test(siteId) && guid.test(id) ?
    `${siteId.toLowerCase()}/${id.toLowerCase()}` : null;
}

export function validateSensitivityPolicy(policy) {
  if (!policy || !Array.isArray(policy.allowed) || !Array.isArray(policy.restricted) ||
      policy.allowed.length + policy.restricted.length > 512)
    throw new Error("Invalid Word sensitivity policy.");
  const allowed = new Set(policy.allowed.map(labelKey));
  const restricted = new Set(policy.restricted.map(labelKey));
  if (allowed.has(null) || restricted.has(null) || [...allowed].some(key => restricted.has(key)))
    throw new Error("Invalid Word sensitivity policy label.");
  return { allowed, restricted };
}

export function sensitivityMetadata(policy) {
  const { allowed, restricted } = validateSensitivityPolicy(policy);
  const labels = keys => [...keys].map(key => {
    const [siteId, id] = key.split("/");
    return { siteId, id };
  });
  return { allowed: labels(allowed), restricted: labels(restricted) };
}

export class SensitivityDenied extends Error {
  constructor() {
    super("TypeOn can’t verify that this document’s sensitivity label allows checking.");
    this.name = "SensitivityDenied";
  }
}

export class DocumentSensitivity {
  #policy;
  #source;
  #generation = 0;
  #state = "unknown";
  #label = null;
  #controller;
  #listeners = new Set();

  constructor(policy, source) {
    this.#policy = validateSensitivityPolicy(policy);
    // A source must bind to this pane's document and notify on every change.
    if (typeof source?.read !== "function" || typeof source?.onChanged !== "function") return;
    try {
      source.onChanged(() => {
        this.#change("unknown", null);
        void this.refresh();
      });
      this.#source = source;
    } catch {
      // An unavailable subscription cannot be used to authorize checking.
    }
  }

  get state() { return this.#state; }
  get signal() { return this.#controller?.signal; }
  current(signal) { return Boolean(signal) && signal === this.signal && !signal.aborted; }

  onChanged(listener) {
    this.#listeners.add(listener);
    return () => this.#listeners.delete(listener);
  }

  #change(state, label) {
    this.#generation++;
    const previous = this.#controller;
    this.#state = state;
    this.#label = label;
    this.#controller = state === "allowed" ? new AbortController() : undefined;
    previous?.abort(new SensitivityDenied());
    for (const listener of this.#listeners) listener(state);
  }

  async refresh() {
    if (!this.#source) return;
    const generation = this.#generation;
    let observation;
    try { observation = await this.#source.read(); } catch { observation = undefined; }
    if (generation !== this.#generation) return;

    const label = labelKey(observation);
    const state = observation === null ? "unlabeled" : this.#policy.restricted.has(label) ? "restricted" :
      this.#policy.allowed.has(label) ? "allowed" : "unknown";
    if (state !== this.#state || label !== this.#label) this.#change(state, label);
    return this.signal;
  }

  async begin() {
    const signal = await this.refresh();
    if (!this.current(signal)) throw new SensitivityDenied();
    return signal;
  }

  async verify(signal) {
    if (!this.current(signal) || await this.refresh() !== signal || !this.current(signal)) throw new SensitivityDenied();
  }
}

export function deploymentSensitivity(document) {
  const config = document.querySelector('meta[name="typeon-word-sensitivity"]');
  if (!config) return null;
  try {
    return new DocumentSensitivity(JSON.parse(atob(config.content)));
  } catch {
    return new DocumentSensitivity({ allowed: [], restricted: [] });
  }
}
