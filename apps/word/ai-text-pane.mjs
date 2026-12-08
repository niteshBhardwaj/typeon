import { credentials } from "./report-client.mjs";

const api = "/api/ai-text/";
const verdicts = {
  stronger: "AI-like signals detected",
  weaker: "No strong AI-like signal",
  mixed: "Mixed signals",
  uncertain: "Uncertain",
  abstained: "No estimate",
};

async function call(method, path, authorization, signal, paragraphs) {
  const headers = { Authorization: authorization };
  if (paragraphs) headers["Content-Type"] = "application/json";
  const response = await fetch(api + path, { method, headers, signal, credentials: "omit", redirect: "error",
    cache: "no-store", body: paragraphs ? JSON.stringify({ paragraphs }) : undefined });
  if (response.status === 401) throw new Error("Check the TypeOn account ID and access key.");
  if (response.status === 403) throw new Error("This account’s tier does not include the AI-text estimate.");
  if (response.status === 429) throw new Error("The detector is busy. Wait a moment and try again.");
  if (!response.ok) throw new Error("The estimate is unavailable. Try again later.");
  return response.json();
}

export async function checkAiText(authorization, signal, capture, phase, request = call, sensitivity = null) {
  const permission = await sensitivity?.begin();
  if (permission) signal = AbortSignal.any([signal, permission]);
  signal.throwIfAborted();
  await request("GET", "access", authorization, signal);
  if (permission) await sensitivity.verify(permission);
  signal.throwIfAborted();
  phase("Reading the Word document…");
  signal.throwIfAborted();
  const scope = await capture(() => !signal.aborted && (!permission || sensitivity.current(permission)));
  signal.throwIfAborted();
  if (!scope) throw new Error("Word could not read the body of this document.");
  const paragraphs = scope.paragraphs.map(({ text, deleted }) =>
    deleted ? text.slice(0, deleted.start) + " " + text.slice(deleted.end) : text);
  phase("Estimating signals…");
  if (permission) await sensitivity.verify(permission);
  signal.throwIfAborted();
  const result = await request("POST", "estimate", authorization, signal, paragraphs);
  if (permission) await sensitivity.verify(permission);
  signal.throwIfAborted();
  return { scope, result };
}

function summarize(scope, result) {
  const tier = result.tier === "organization" ? "Organization" : "Individual";
  const { stronger, weaker, uncertain } = result.windows;
  const counts = [];
  if (stronger) counts.push(stronger + " stronger");
  if (weaker) counts.push(weaker + " weaker");
  if (uncertain) counts.push(uncertain + " uncertain");
  const coverage = tier + " access. Assessed " + result.assessedWords + " of " + result.totalWords +
    " captured words across " + result.assessedParagraphs + " of " + scope.paragraphs.length + " captured body paragraphs.";
  const limits = (scope.skipped ? " Skipped " + scope.skipped + " oversized paragraphs." : "") +
    (scope.truncated ? " The scan reached the document size limit." : "");
  const { short, language, tokenLimit } = result.omittedWords;
  const omissions = [];
  if (short) omissions.push(short + " words in paragraphs under 100 words");
  if (language) omissions.push(language + " words in passages where English could not be confirmed");
  if (tokenLimit) omissions.push(tokenLimit + " words in passages above the model’s token limit");
  return { verdict: verdicts[result.label], coverage: coverage + limits,
    signals: counts.length ? "Passage signals: " + counts.join(", ") + "." : "",
    omissions: omissions.length ? "Without an estimate: " + omissions.join(", ") + "." : "" };
}

export async function connectAiText(adapter, sensitivity = null) {
  const panel = document.querySelector("#ai-text");
  const form = panel.querySelector("form");
  const status = panel.querySelector("[role=status]");
  const start = form.querySelector("[data-estimate]");
  const stop = form.querySelector("[data-cancel]");
  const output = panel.querySelector("[data-result]");
  let active;

  function controls() {
    start.disabled = Boolean(active);
    stop.disabled = !active;
  }
  function cancel(message) {
    active?.abort();
    active = undefined;
    controls();
    status.textContent = message;
    output.hidden = true;
  }
  sensitivity?.onChanged(() => {
    cancel("");
    for (const node of output.querySelectorAll("[data-verdict], [data-coverage], [data-signals], [data-omissions]"))
      node.textContent = "";
  });
  form.addEventListener("input", () => cancel(""));
  stop.addEventListener("click", () => cancel("Estimate cancelled."));
  panel.addEventListener("toggle", () => { if (!panel.open && active) cancel("Estimate cancelled."); });
  document.addEventListener("visibilitychange", () => { if (document.hidden && active) cancel("Estimate cancelled."); });
  form.addEventListener("submit", async event => {
    event.preventDefault();
    if (active) return;
    const run = active = new AbortController();
    controls();
    output.hidden = true;
    status.textContent = "Checking account access…";
    try {
      const { scope, result } = await checkAiText(credentials(form), AbortSignal.any([run.signal, AbortSignal.timeout(45_000)]),
        current => adapter.captureBodySnapshot(current), phase => { status.textContent = phase; }, undefined, sensitivity);
      if (active !== run) return;
      for (const [name, value] of Object.entries(summarize(scope, result))) {
        const item = output.querySelector("[data-" + name + "]");
        item.textContent = value;
        item.hidden = !value;
      }
      output.hidden = false;
      status.textContent = "";
    } catch (error) {
      if (active === run) status.textContent = error.name === "TimeoutError" ? "The estimate timed out. Try again." :
        error instanceof TypeError ? "The estimate is unavailable. Try again later." : error.message;
    } finally {
      if (active === run) {
        active = undefined;
        controls();
      }
    }
  });

  try {
    const response = await fetch(api + "config", { credentials: "omit", redirect: "error", cache: "no-store",
      signal: AbortSignal.timeout(5000) });
    if (!response.ok) throw new Error();
    status.textContent = "";
    form.hidden = false;
  } catch {
    status.textContent = "The AI-text estimate is unavailable on this Word installation.";
  }
}
