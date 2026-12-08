import { Authorship, wordHistoryStore } from "./authorship.mjs";
import { connectManagedAuthorship } from "./managed-authorship.mjs";

const labels = {
  preexisting: "Existing text · origin unknown",
  unobserved: "Tracking gap · origin unknown",
  pause: "Tracking paused · origin unknown until resumed",
  resume: "Tracking resumed",
  stop: "Tracking stopped",
  proofreading: "TypeOn proofreading edit",
  generative: "TypeOn generative edit",
  unknown: "Word change · origin unknown",
};

export function connectAuthorship(office, createAdapter, sensitivity = null) {
  const panel = document.querySelector("#authorship");
  const status = panel.querySelector("#authorship-status");
  const phase = panel.querySelector("#authorship-phase");
  const list = panel.querySelector("ol");
  const buttons = [...panel.querySelectorAll("button[data-action]")];
  const confirmation = panel.querySelector("#confirm-authorship-deletion");
  let pending = false;
  let ready = false;
  function accessChanged() {
    if (!permitted()) {
      tracker.suspend();
      confirmation.hidden = true;
    }
    render();
  }
  const hasAccountPermission = connectManagedAuthorship(panel.querySelector("#authorship-work-account"), accessChanged);
  const permitted = () => hasAccountPermission() && (!sensitivity || Boolean(sensitivity.signal));
  const tracker = new Authorship(wordHistoryStore(office.context.document.settings), render, undefined, undefined, permitted);
  sensitivity?.onChanged(accessChanged);

  function render() {
    const enabled = permitted();
    document.querySelector("#authorship-report").hidden = !enabled;
    const view = tracker.view;
    phase.textContent = enabled && view.phase === "active" ? " · Tracking" :
      enabled && view.phase === "paused" ? " · Paused" : " · Off";
    const message = !enabled ? "Connect an eligible work account to use Authorship." :
      view.failure ? "Word couldn’t save Authorship. Reopen the pane to check the saved history." :
      !ready ? "Authorship requires Word paragraph events and document settings." :
      view.interrupted ? "Tracking ended when the pane closed. Edits since then have unknown origin." :
      view.truncated ? "Showing the most recent 200 events saved with this document." :
      view.count ? "History saves with the document." : "Start tracking to keep an edit history for this document.";
    if (status.textContent !== message) status.textContent = message;
    for (const button of buttons) {
      button.hidden = !enabled || button.dataset.phase !== view.phase || (button.dataset.action === "delete" && !view.count);
      button.disabled = pending || !ready || view.failure;
    }
    list.replaceChildren(...(enabled ? view.entries.slice().reverse() : []).map(entry => {
      const row = document.createElement("li");
      const label = document.createElement("strong");
      label.textContent = labels[entry?.kind] ?? "Origin unknown";
      const meta = document.createElement("small");
      const timestamp = new Date(entry?.at);
      const time = Number.isNaN(timestamp.valueOf()) ? "" : timestamp.toLocaleString();
      const changeCount = entry?.ranges?.length;
      const detail = changeCount ? ` · ${changeCount} ${changeCount === 1 ? "replacement" : "replacements"}` :
        entry?.source ? ` · ${entry.source === "remote" ? "Remote" : entry.source === "local" ? "Local" : "Unspecified"} Word event` : "";
      meta.textContent = time + detail;
      row.append(label, meta);
      return row;
    }));
  }

  async function transition(action) {
    pending = true;
    confirmation.hidden = true;
    render();
    await tracker.transition(action);
    pending = false;
    render();
    (buttons.find(button => !button.hidden && !button.disabled) ?? panel.querySelector("summary")).focus();
  }

  for (const button of buttons) button.addEventListener("click", () => {
    if (button.dataset.action !== "delete") return transition(button.dataset.action);
    confirmation.hidden = false;
    confirmation.querySelector("[data-confirm]").focus();
  });
  confirmation.querySelector("[data-confirm]").addEventListener("click", () => transition("delete"));
  confirmation.querySelector("[data-cancel]").addEventListener("click", () => {
    confirmation.hidden = true;
    buttons.find(button => button.dataset.action === "delete").focus();
  });

  const adapter = createAdapter(tracker);
  adapter.listenForAuthorship().then(() => { ready = true; render(); }, render);
  render();
  return adapter;
}
