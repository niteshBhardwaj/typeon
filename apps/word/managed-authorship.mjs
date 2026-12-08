import { credentials } from "./report-client.mjs";

export function allowsAuthorship(policy, account) {
  return policy?.account === account && [0, 1].includes(policy.deployment) &&
    Array.isArray(policy.excludedApps) && policy.excludedApps.every(name =>
      typeof name === "string" && name.toLowerCase() !== "winword.exe") &&
    Number.isInteger(policy.disabled) && policy.disabled >= 0 && policy.disabled <= 15 && !(policy.disabled & 4) &&
    Number.isInteger(policy.lifetimeSeconds) && policy.lifetimeSeconds >= 30 && policy.lifetimeSeconds <= 900;
}

export function connectManagedAuthorship(form, onChange) {
  if (!document.querySelector('meta[name="typeon-managed-authorship"]')) return () => true;
  const status = form.querySelector("[role=status]");
  const disconnect = form.querySelector("[data-disconnect]");
  let session;
  let deadline = 0;
  const allowed = () => Boolean(session) && performance.now() < deadline;
  const report = () => {
    status.textContent = allowed() ? "Work policy allows Authorship." : "A current work policy is required for Authorship.";
    onChange();
  };
  async function refresh(current) {
    if (!current || current.pending || performance.now() < current.retry) return;
    current.pending = true;
    const started = performance.now();
    current.retry = started + 15000;
    try {
      const response = await fetch("/api/managed-authorship/policy", { headers: { Authorization: current.authorization },
        redirect: "error", credentials: "omit", cache: "no-store", signal: AbortSignal.timeout(4000) });
      if (response.status >= 500) return;
      const policy = response.ok ? await response.json() : null;
      if (session !== current) return;
      if (deadline && !allowed()) {
        deadline = 0;
        report();
      }
      deadline = allowsAuthorship(policy, current.account) ? started + policy.lifetimeSeconds * 1000 : 0;
      report();
    } catch {
      // An interrupted lookup leaves the previous deadline in place.
    } finally {
      current.pending = false;
    }
  }
  form.hidden = false;
  form.addEventListener("submit", event => {
    event.preventDefault();
    try {
      const authorization = credentials(form);
      deadline = 0;
      session = { authorization, account: form.elements.account.value.trim(), retry: 0 };
      form.elements.key.value = "";
      disconnect.hidden = false;
      report();
      void refresh(session);
    } catch (error) {
      status.textContent = error.message;
    }
  });
  disconnect.addEventListener("click", () => {
    session = undefined;
    deadline = 0;
    form.reset();
    disconnect.hidden = true;
    report();
  });
  setInterval(() => {
    if (deadline && !allowed()) {
      deadline = 0;
      report();
    }
    void refresh(session);
  }, 1000);
  return allowed;
}
