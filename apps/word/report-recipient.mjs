import { credentials, requestReport } from "./report-client.mjs";
import { validateReport } from "./authorship-report.mjs";
import { renderReport } from "./report-view.mjs";

const id = location.pathname.split("/").at(-1);
const form = document.querySelector("#recipient-auth");
const status = document.querySelector("#recipient-status");
const container = document.querySelector("#received-report");
const signOut = document.querySelector("#report-sign-out");
const submit = form.querySelector("button");
let authorization;
let checking = false;
let previous;
let timer;

function reset() {
  authorization = previous = undefined;
  clearInterval(timer);
  timer = undefined;
  form.hidden = false;
  signOut.hidden = true;
  container.replaceChildren();
}

async function check() {
  if (!authorization || checking) return;
  const session = authorization;
  checking = true;
  try {
    const incoming = await requestReport(session, { id, signal: AbortSignal.timeout(5000) });
    if (authorization !== session) return;
    const report = validateReport(incoming);
    if (!report) throw new Error("The share contains an invalid report.");
    form.hidden = true;
    signOut.hidden = false;
    status.textContent = "";
    const next = JSON.stringify(report);
    if (next !== previous) renderReport(container, report);
    previous = next;
    timer ??= setInterval(check, 5000);
  } catch (error) {
    if (authorization === session) {
      reset();
      status.textContent = error.message;
    }
  } finally {
    checking = false;
    submit.disabled = false;
  }
}

form.addEventListener("submit", async event => {
  event.preventDefault();
  try {
    authorization = credentials(form);
    form.elements.key.value = "";
    submit.disabled = true;
    await check();
  } catch (error) { status.textContent = error.message; }
});
signOut.addEventListener("click", reset);
document.addEventListener("visibilitychange", () => { if (!document.hidden) check(); });
