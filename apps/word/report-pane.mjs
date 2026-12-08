import { canvasAssignment, createReport, validateReport } from "./authorship-report.mjs";
import { credentials, requestReport } from "./report-client.mjs";
import { renderReport } from "./report-view.mjs";

export function connectReports(tracker, sensitivity = null) {
  const form = document.querySelector("#report-form");
  const panel = form.closest("details");
  const status = panel.querySelector("#report-status");
  const preview = panel.querySelector("#report-preview");
  const share = form.querySelector("[value=share]");
  const manage = form.querySelector("[value=manage]");
  const ownerLinks = panel.querySelector("#report-links");
  const handoff = panel.querySelector("#canvas-handoff");
  const link = handoff.querySelector("input");
  const canvas = handoff.querySelector("a");
  const handoffDescription = handoff.querySelector("p");
  let current;
  let currentEntries;
  let request;
  let destination;
  let ready = false;

  fetch("/api/authorship/config", { cache: "no-store", credentials: "omit" }).then(async response => {
    if (!response.ok) throw new Error();
    const config = await response.json();
    ready = config.sharing === true;
    destination = canvasAssignment(config.canvasAssignment);
    if (destination) {
      canvas.href = destination;
      canvas.textContent = destination;
    }
    manage.disabled = !ready;
    share.disabled = !ready || !current;
    status.textContent = ready ? "" : "Report previews are available. Sharing is unavailable on this server.";
  }).catch(() => { status.textContent = "Report previews are available. Sharing is unavailable on this server."; });

  function forgetPreview() {
    current = request = undefined;
    currentEntries = undefined;
    share.disabled = true;
    preview.replaceChildren();
  }
  sensitivity?.onChanged(() => {
    forgetPreview();
    clearAccountResults();
    status.textContent = "";
  });

  form.querySelectorAll("[name=scope], [name=replay]").forEach(input => input.addEventListener("change", forgetPreview));
  form.addEventListener("submit", async event => {
    event.preventDefault();
    if (!tracker.permitted()) {
      forgetPreview();
      return;
    }
    const action = event.submitter?.value;
    if (!action) return;
    status.textContent = "";
    if (action === "preview") {
      forgetPreview();
      const snapshot = tracker.view;
      const draft = createReport(snapshot, Number(form.elements.scope.value), form.elements.replay.checked);
      current = snapshot.failure ? null : validateReport(draft);
      if (!current) {
        status.textContent = "Capture Authorship history before creating a report.";
        return;
      }
      renderReport(preview, current);
      currentEntries = snapshot.entries;
      share.disabled = !ready;
      return;
    }
    if (!ready || action === "share" && !current) return;
    if (action === "share" && (tracker.view.failure || tracker.view.entries !== currentEntries)) {
      forgetPreview();
      status.textContent = "The Word history changed. Preview the current history before sharing.";
      return;
    }
    await withCredentials(async (authorization, signal) => {
      if (action === "share") {
        const recipient = form.elements.recipient.value.trim();
        const days = Number(form.elements.expires.value);
        if (!request || request.recipient !== recipient || request.days !== days || request.authorization !== authorization) {
          request = { id: crypto.randomUUID(), recipient, days, authorization };
        }
        signal?.throwIfAborted();
        const created = await requestReport(authorization, { method: "POST", signal, body: { report: current, recipient, days, request: request.id } });
        if (signal) await sensitivity.verify(signal);
        showHandoff(created);
        status.textContent = `Report shared with ${created.recipient}.`;
        forgetPreview();
      }
      const links = await requestReport(authorization, { signal });
      if (signal) await sensitivity.verify(signal);
      renderLinks(links);
    });
  });

  async function withCredentials(action) {
    if (form.querySelector("fieldset").disabled) return;
    const fields = form.querySelector("fieldset");
    let signal;
    try {
      const authorization = credentials(form);
      fields.disabled = true;
      signal = await sensitivity?.begin();
      await action(authorization, signal);
    } catch (error) {
      if (!signal?.aborted) status.textContent = error.message;
    } finally {
      fields.disabled = false;
    }
  }

  function clearAccountResults() {
    request = undefined;
    ownerLinks.replaceChildren();
    handoff.hidden = true;
    link.value = "";
  }
  form.elements.key.addEventListener("input", clearAccountResults);
  form.elements.account.addEventListener("input", clearAccountResults);

  function showHandoff(report) {
    handoff.hidden = false;
    link.value = report.url;
    handoffDescription.textContent = destination ?
      `Review the destination below. In Canvas, submit the report link using Website URL. The instructor needs the TypeOn account ${report.recipient}.` :
      `Only the author and the TypeOn account ${report.recipient} can open this report.`;
    canvas.hidden = !destination;
  }

  handoff.querySelector("button").addEventListener("click", async () => {
    link.select();
    try {
      await navigator.clipboard.writeText(link.value);
      status.textContent = "Report link copied.";
    } catch {
      status.textContent = "The link is selected. Press Ctrl+C to copy it.";
    }
  });

  function renderLinks(reports) {
    ownerLinks.replaceChildren(...reports.map(report => {
      const entry = document.createElement("li");
      const text = document.createElement("p");
      text.textContent = `Shared with ${report.recipient} · Expires ${new Date(report.expires).toLocaleString()}`;
      const actions = document.createElement("div");
      actions.className = "actions";
      const use = document.createElement("button");
      use.textContent = "Show link";
      use.onclick = () => showHandoff(report);
      const revoke = document.createElement("button");
      revoke.textContent = "Revoke link";
      revoke.onclick = () => withCredentials(async (authorization, signal) => {
        revoke.disabled = true;
        try {
          await requestReport(authorization, { id: report.id, method: "DELETE", signal });
          if (signal) await sensitivity.verify(signal);
          if (link.value === report.url) { handoff.hidden = true; link.value = ""; }
          status.textContent = "Report link revoked.";
          const links = await requestReport(authorization, { signal });
          if (signal) await sensitivity.verify(signal);
          renderLinks(links);
        } finally { revoke.disabled = false; }
      });
      actions.append(use, revoke);
      entry.append(text, actions);
      return entry;
    }));
  }
}
