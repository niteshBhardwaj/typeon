import { SourceScan } from "./source-matches.mjs";

const styleOptions = { apa: "APA 7", mla: "MLA 9", chicago: "Chicago 18" };

async function loadCorpus(signal) {
  const response = await fetch("./source-library/corpus.json", {
    signal: AbortSignal.any([signal, AbortSignal.timeout(15_000)]),
    redirect: "error",
  });
  if (response.status === 404) throw new Error("No authorized source corpus is configured.");
  if (!response.ok) throw new Error("The authorized source corpus is unavailable.");
  return response.json();
}

function matchInWorker(paragraphs, sources, signal) {
  return new Promise((resolve, reject) => {
    signal.throwIfAborted();
    const worker = new Worker(new URL("./source-match-worker.mjs", import.meta.url), { type: "module" });
    const finish = (callback, value) => {
      worker.terminate();
      signal.removeEventListener("abort", abort);
      callback(value);
    };
    const abort = () => finish(reject, signal.reason);
    signal.addEventListener("abort", abort, { once: true });
    worker.onmessage = ({ data }) => finish(resolve, data);
    worker.onerror = () => finish(reject, new Error("Source matching is unavailable."));
    worker.postMessage({ paragraphs, sources });
  });
}

function element(tag, text) {
  const node = document.createElement(tag);
  if (text !== undefined) node.textContent = text;
  return node;
}

function selectField(name, choices) {
  const label = element("label", name);
  const select = element("select");
  for (const [value, text] of Object.entries(choices)) {
    const option = element("option", text);
    option.value = value;
    select.add(option);
  }
  label.append(select);
  return { label, select };
}

function citationMarkup(html) {
  const template = element("template");
  template.innerHTML = html;
  const clean = parent => {
    const result = document.createDocumentFragment();
    for (const node of parent.childNodes) {
      if (node.nodeType === Node.TEXT_NODE) result.append(node.cloneNode());
      else if (["I", "B", "SUP", "SUB"].includes(node.tagName)) {
        const format = element(node.tagName.toLowerCase());
        format.append(clean(node));
        result.append(format);
      } else if (node.tagName === "DIV" || node.tagName === "SPAN") result.append(clean(node));
    }
    return result;
  };
  return clean(template.content);
}

async function writeCitation(citation, preview, fallback) {
  const html = "<p>" + preview.innerHTML + "</p>";
  try {
    await navigator.clipboard.write([new ClipboardItem({
      "text/plain": new Blob([citation], { type: "text/plain" }),
      "text/html": new Blob([html], { type: "text/html" }),
    })]);
    return true;
  } catch {
    const copy = event => {
      event.clipboardData.setData("text/plain", citation);
      event.clipboardData.setData("text/html", html);
      event.preventDefault();
    };
    document.addEventListener("copy", copy, { once: true });
    try {
      if (document.execCommand("copy")) return true;
    } catch {
      // Leave the citation selected for the host's own clipboard command.
    } finally {
      document.removeEventListener("copy", copy);
    }
    fallback.hidden = false;
    fallback.focus();
    fallback.select();
    return false;
  }
}

function renderMatch(match, passage, source) {
  const item = element("li");
  const title = element("strong", source.title);
  const found = element("p", "Paragraph " + (Number(match.paragraphId) + 1));
  const excerpt = element("blockquote", passage.text.slice(match.start, match.end));
  const compare = element("details");
  compare.append(element("summary", "Source passage and rights"),
    element("blockquote", source.text.slice(match.sourceStart, match.sourceEnd)), element("p", source.rights));
  if (source.url) {
    const link = element("a", "Open source");
    link.href = source.url;
    link.target = "_blank";
    link.rel = "noopener noreferrer";
    compare.append(link);
  }
  item.append(title, found, excerpt, compare);
  if (source.missing.length) item.append(element("p", "Missing source metadata: " + source.missing.join(" and ") + "."));

  const style = selectField("Citation style", styleOptions);
  const part = selectField("Citation type", { reference: "Reference", inline: "In-text citation" });
  const preview = element("p");
  preview.className = "source-citation";
  preview.setAttribute("aria-live", "polite");
  const button = element("button", "Copy citation");
  button.type = "button";
  const copyStatus = element("p");
  copyStatus.setAttribute("role", "status");
  const fallback = element("textarea");
  fallback.setAttribute("aria-label", "Citation text");
  fallback.readOnly = true;
  fallback.hidden = true;
  function update() {
    const citation = source.citations[style.select.value];
    part.select.options[1].textContent = style.select.value === "chicago" ? "Note" : "In-text citation";
    preview.replaceChildren(citationMarkup(citation.html[part.select.value]));
    fallback.value = citation.text[part.select.value];
    fallback.hidden = true;
    copyStatus.textContent = "";
  }
  style.select.addEventListener("change", update);
  part.select.addEventListener("change", update);
  button.addEventListener("click", async () => {
    button.disabled = true;
    const copied = await writeCitation(fallback.value, preview, fallback);
    copyStatus.textContent = copied ? "Citation copied." : "Press Ctrl+C to copy the selected citation.";
    button.disabled = false;
  });
  item.append(style.label, part.label, preview, button, copyStatus, fallback);
  update();
  return item;
}

export function connectSources(adapter, sensitivity = null) {
  const panel = document.querySelector("#source-matches");
  const start = panel.querySelector("[data-scan]");
  const stop = panel.querySelector("[data-cancel]");
  const status = panel.querySelector("[role=status]");
  const results = panel.querySelector("ol");
  const scan = new SourceScan(current => adapter.captureBodySnapshot(current), loadCorpus, matchInWorker);
  const controls = () => {
    start.disabled = scan.running;
    stop.disabled = !scan.running;
  };
  function cancel() {
    if (!scan.running) return;
    scan.cancel();
    status.textContent = "Scan cancelled.";
    controls();
  }
  stop.addEventListener("click", cancel);
  panel.addEventListener("toggle", () => { if (!panel.open) cancel(); });
  document.addEventListener("visibilitychange", () => { if (document.hidden) cancel(); });
  sensitivity?.onChanged(() => {
    cancel();
    results.replaceChildren();
    status.textContent = "";
  });
  start.addEventListener("click", async () => {
    if (sensitivity && !sensitivity.signal) return;
    results.replaceChildren();
    try {
      const pending = scan.scan(phase => { status.textContent = phase; });
      controls();
      const result = await pending;
      if (!result) return;
      const { scope, corpus, matches, truncated } = result;
      const paragraphs = new Map(scope.paragraphs.map(paragraph => [paragraph.id, paragraph]));
      const sources = new Map(corpus.sources.map(source => [source.id, source]));
      results.append(...matches.map(match => renderMatch(match, paragraphs.get(match.paragraphId), sources.get(match.sourceId))));
      const count = matches.length === 1 ? "1 match" : matches.length + " matches";
      const coverage = " Scanned " + scope.paragraphs.length + " body paragraphs.";
      status.textContent = (matches.length ? count + " in " : "No matches in ") + corpus.name + "." + coverage +
        (scope.skipped ? " Skipped " + scope.skipped + " oversized paragraphs." : "") +
        (scope.truncated ? " The scan reached the document size limit." : "") +
        (truncated ? " The scan reached the match limit." : "");
    } catch (error) {
      status.textContent = error instanceof TypeError || error.name === "TimeoutError" || error instanceof SyntaxError ?
        "The authorized source corpus is unavailable." : error.message;
    } finally {
      controls();
    }
  });
  controls();
}
