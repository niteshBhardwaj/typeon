import { reportLabels } from "./authorship-report.mjs";

export function renderReport(container, report) {
  const make = (tag, value) => Object.assign(document.createElement(tag), { textContent: value });
  container.replaceChildren(make("p", `${report.count} observations in the selected Authorship history.`));
  const counts = make("ul", "");
  counts.append(make("li", `Proofreading edits: ${report.counts.proofreading}`),
    make("li", `Generative edits: ${report.counts.generative}`),
    make("li", `Word changes with unknown origin: ${report.counts.unknown}`));
  container.append(counts,
    make("p", "Word change notices can overlap verified edits. The counts describe events in the selected history."));
  if (report.hasGaps || report.truncated) container.append(make("p",
    `${report.hasGaps ? "The history has intervals with unknown origin. " : ""}${report.truncated ? "Earlier events are outside this report." : ""}`));
  if (!report.replay) {
    container.append(make("p", "Replay is off."));
    return;
  }
  container.append(make("h2", "Event replay"), make("p", "Step through the recorded events. Document text stays private."));
  const controls = make("div", "");
  controls.className = "actions";
  const back = make("button", "Previous");
  const next = make("button", "Next");
  back.type = next.type = "button";
  const step = make("p", "");
  step.setAttribute("aria-live", "polite");
  let index = 0;
  function show() {
    const event = report.replay[index];
    step.textContent = `${index + 1} of ${report.replay.length} · ${reportLabels[event.kind]} · ${new Date(event.at).toLocaleString()}`;
    back.disabled = index === 0;
    next.disabled = index === report.replay.length - 1;
  }
  back.onclick = () => { index--; show(); };
  next.onclick = () => { index++; show(); };
  controls.append(back, next);
  container.append(step, controls);
  show();
}
