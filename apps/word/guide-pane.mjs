import { credentials } from "./report-client.mjs";

const prefix = "/api/style-guides/";

export function sameGuide(first, second) {
  return Boolean(first && second && first.organization === second.organization &&
    first.group === second.group && first.version === second.version);
}

export function brandDescription(feedback) {
  if (feedback.outcome === "discouraged") return feedback.discouraged.join(", ") + " signals are discouraged for this audience.";
  if (feedback.outcome === "aligned") return feedback.preferred.join(", ") + " signals match this audience’s preferred tone.";
  return "There is no clear match to this audience’s preferred or discouraged tones.";
}

export function connectGuide(onChange) {
  const panel = document.querySelector("#organization-guide");
  const form = panel.querySelector("form");
  const status = panel.querySelector("[role=status]");
  const disconnect = panel.querySelector("[data-disconnect]");
  let account;

  form.addEventListener("submit", event => {
    event.preventDefault();
    try {
      const [id, key] = credentials(form).slice("Bearer ".length).split(".");
      account = { id, key };
      form.elements.key.value = "";
      disconnect.hidden = false;
      status.textContent = "Guide selected. Review the document to check access and load the latest version.";
      onChange();
    } catch (error) {
      status.textContent = error.message;
    }
  });
  disconnect.addEventListener("click", () => {
    account = undefined;
    form.reset();
    disconnect.hidden = true;
    status.textContent = "Using local writing checks.";
    onChange();
  });
  fetch(prefix + "config", { cache: "no-store", credentials: "omit", signal: AbortSignal.timeout(3000) })
    .then(response => { panel.hidden = !response.ok; }, () => {});

  return async function loadGuide() {
    const current = account;
    if (!current) return null;
    try {
      const response = await fetch(prefix + "accounts/" + current.id, { headers: { Authorization: "Bearer " + current.key },
        cache: "no-store", credentials: "omit", redirect: "error", signal: AbortSignal.timeout(3000) });
      if (account !== current) return null;
      if (!response.ok) throw new Error();
      const access = await response.json();
      if (account !== current) return null;
      const guide = access.guide;
      if (access.account !== current.id || !guide || access.organization !== guide.organization ||
          access.group !== guide.group || !Number.isSafeInteger(guide.version) || guide.version < 1 ||
          !Array.isArray(guide.pack?.rules)) throw new Error();
      status.textContent = guide.organization + "/" + guide.group + " · version " + guide.version;
      return guide;
    } catch {
      if (account === current) status.textContent = "The organization guide is unavailable. Local writing checks are available.";
      return null;
    }
  };
}
