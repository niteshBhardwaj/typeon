import { credentials } from "./report-client.mjs";

const prefix = "/api/knowledge/";
const recheckMs = 5_000;

export function findKnowledge(terms, paragraphs) {
  const patterns = new Map();
  for (const term of terms) {
    for (const name of [term.term, ...term.aliases]) {
      const label = name.normalize();
      const key = label.toUpperCase();
      if (!patterns.has(key)) patterns.set(key, []);
      patterns.get(key).push({ label, term });
    }
  }
  const sources = paragraphs.flatMap(({ text, deleted }) => deleted ?
    [text.slice(0, deleted.start).normalize(), text.slice(deleted.end).normalize()] : [text.normalize()]);
  const found = new Map();
  for (const entries of patterns.values()) {
    const label = entries[0].label.replace(/[.*+?^\${}()|[\]\\]/g, "\\$&");
    const word = "[\\p{L}\\p{M}\\p{N}_]";
    const matcher = new RegExp("(?<!" + word + ")" + label + "(?!" + word + ")", "giu");
    for (const [part, text] of sources.entries()) {
      for (const match of text.matchAll(matcher)) {
        const terms = new Map(entries.filter(entry => !entry.term.matchCase || entry.label === match[0])
          .map(({ term }) => [term.id, term]));
        if (terms.size !== 1) continue;
        const term = terms.values().next().value;
        const previous = found.get(term.id);
        if (!previous || previous.part > part || (previous.part === part && previous.start > match.index))
          found.set(term.id, { id: term.id, label: match[0], part, start: match.index });
      }
    }
  }
  return [...found.values()].sort((a, b) => a.part - b.part || a.start - b.start || a.id.localeCompare(b.id)).slice(0, 30);
}

export function catalogStillCurrent(before, after, matches) {
  return before.organization === after.organization && before.group === after.group && before.version === after.version &&
    matches.every(match => after.terms.some(term => term.id === match.id));
}

function editSafeLink(value) {
  try {
    const url = new URL(value);
    return url.protocol === "https:" && !url.username && !url.password ? url.href : null;
  } catch { return null; }
}

export function connectKnowledge(adapter, sensitivity = null) {
  const panel = document.querySelector("#knowledge");
  const form = panel.querySelector("form");
  const status = panel.querySelector("[role=status]");
  const list = panel.querySelector("ol");
  const definition = panel.querySelector("[data-definition]");
  const rescan = panel.querySelector("[data-scan]");
  const disconnect = panel.querySelector("[data-disconnect]");
  let selected;
  let view;
  let request = 0;
  let timer;
  let verifiedUntil = 0;
  let checking;

  fetch(prefix + "config", { cache: "no-store", credentials: "omit", signal: AbortSignal.timeout(3000) })
    .then(response => { panel.hidden = !response.ok; }, () => {});

  function clear(message = "") {
    request++;
    clearInterval(timer);
    timer = undefined;
    checking = undefined;
    view = undefined;
    list.replaceChildren();
    definition.replaceChildren();
    definition.hidden = true;
    status.textContent = message;
  }

  async function getCatalog(account) {
    const response = await fetch(prefix + "accounts/" + account.id, { headers: { Authorization: "Bearer " + account.key },
      cache: "no-store", credentials: "omit", redirect: "error", signal: AbortSignal.timeout(3000) });
    if (!response.ok) throw new Error("Company terms are unavailable or your account does not have access.");
    const catalog = await response.json();
    if (catalog.account !== account.id || !Number.isSafeInteger(catalog.version) || catalog.version < 0 || !Array.isArray(catalog.terms))
      throw new Error("The company catalog could not be verified.");
    return catalog;
  }

  async function scan() {
    if (!selected || !panel.open || document.hidden || sensitivity && !sensitivity.signal) return;
    clear("Checking access to company terms…");
    const account = selected;
    const generation = request;
    const current = () => request === generation && panel.open && !document.hidden;
    try {
      const catalog = await getCatalog(account);
      if (!current()) return;
      const checked = Date.now();
      const snapshot = catalog.terms.length ? await adapter.captureBodySnapshot(current) : { paragraphs: [] };
      if (!snapshot || !current()) return;
      const matches = findKnowledge(catalog.terms, snapshot.paragraphs);
      if (Date.now() >= checked + recheckMs * 2) {
        clear("The catalog expired during the scan. Find terms again.");
        return;
      }
      view = { catalog, matches };
      verifiedUntil = checked + recheckMs * 2;
      const scope = snapshot.truncated || snapshot.skipped ? " The scan covered part of the document body." : "";
      status.textContent = (matches.length ? "Choose a highlighted term to open its company definition." :
        "No unambiguous company terms were found.") + scope +
        " Checked at " + new Date(catalog.checkedAt).toLocaleTimeString() + ".";
      for (const match of matches) {
        const item = document.createElement("li");
        const button = document.createElement("button");
        button.type = "button";
        button.className = "knowledge-term";
        button.textContent = match.label;
        button.addEventListener("click", () => { void recheck(match.id); });
        item.append(button);
        list.append(item);
      }
      if (matches.length) timer = setInterval(() => { void recheck(); }, recheckMs);
    } catch {
      if (current()) clear("Company terms are unavailable or your account does not have access.");
    }
  }

  async function recheck(termId) {
    const displayed = view;
    if (!displayed) return;
    if (Date.now() >= verifiedUntil) return clear("The company catalog expired. Find terms again.");
    const pending = checking ??= getCatalog(selected);
    try {
      const fresh = await pending;
      if (view !== displayed) return;
      if (!catalogStillCurrent(displayed.catalog, fresh, displayed.matches))
        return clear("The company catalog changed. Find terms again.");
      verifiedUntil = Date.now() + recheckMs * 2;
      if (termId) showDefinition(fresh.terms.find(term => term.id === termId));
    } catch {
      if (view === displayed) clear("Company terms are unavailable or your account does not have access.");
    } finally {
      if (checking === pending) checking = undefined;
    }
  }

  function showDefinition(term) {
    definition.replaceChildren();
    const append = (tag, text) => {
      const node = document.createElement(tag);
      node.textContent = text;
      definition.append(node);
      return node;
    };
    append("h2", term.term);
    append("p", term.definition);
    append("small", "Company glossary · " + term.list);
    if (term.contact) append("p", "Contact · " + term.contact);
    const link = editSafeLink(term.link);
    if (link) {
      const anchor = append("a", "Open reference");
      anchor.href = link;
      anchor.target = "_blank";
      anchor.rel = "noopener noreferrer";
    }
    definition.hidden = false;
  }

  form.addEventListener("submit", event => {
    event.preventDefault();
    try {
      const [id, key] = credentials(form).slice("Bearer ".length).split(".");
      selected = { id, key };
      form.elements.key.value = "";
      rescan.hidden = disconnect.hidden = false;
      void scan();
    } catch (error) {
      clear(error.message);
    }
  });
  rescan.addEventListener("click", () => { void scan(); });
  disconnect.addEventListener("click", () => {
    selected = undefined;
    form.reset();
    rescan.hidden = disconnect.hidden = true;
    clear("Disconnected from Knowledge Share.");
  });
  panel.addEventListener("toggle", () => { if (!panel.open) clear(); });
  document.addEventListener("visibilitychange", () => { if (document.hidden) clear(); });
  sensitivity?.onChanged(() => clear());
}
