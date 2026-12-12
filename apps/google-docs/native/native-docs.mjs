const TOKEN = /^[a-f0-9]{32}$/;
const DOC_ID = /^[\w-]{1,160}$/;
const TAB_ID = /^[\w.-]{1,100}$/;
const REQUEST_WINDOW = 12_000;
const PAIR_WINDOW = 120_000;

function docsPage(url) {
  if (!url) return null;
  const page = new URL(url);
  const path = page.pathname.match(/^\/document\/(?:u\/\d+\/)?d\/([\w-]{1,160})\/edit\/?$/);
  if (page.origin !== "https://docs.google.com" || !path || page.searchParams.has("preview")) return null;
  return { url: page.href, documentId: path[1], tab: page.searchParams.get("tab") };
}

function sidebarSender(sender) {
  if (!Number.isInteger(sender.tab?.id) || !Number.isInteger(sender.frameId) || sender.frameId <= 0 ||
      typeof sender.documentId !== "string" || !sender.documentId || !sender.url || !sender.origin ||
      (sender.documentLifecycle && sender.documentLifecycle !== "active"))
    return false;
  const url = new URL(sender.url);
  return url.origin === sender.origin && url.protocol === "https:" &&
    (url.hostname === "script.google.com" || /^(?:[\w-]+-)?script\.googleusercontent\.com$/.test(url.hostname));
}

// This runs in the top frame's isolated world. It checks focus metadata only.
function editorHasFocus(requestId, arm) {
  const frame = document.activeElement;
  if (document.hidden || !document.hasFocus() ||
      !frame?.matches("iframe.docs-texteventtarget-iframe,iframe.docs-textevent-target-iframe"))
    return false;
  const editor = frame.contentDocument?.activeElement;
  if (!editor || (!editor.isContentEditable && frame.contentDocument.designMode !== "on")) return false;
  if (!arm) return globalThis.typeOnDocsInputGuard?.id === requestId &&
    globalThis.typeOnDocsInputGuard.frame === frame && globalThis.typeOnDocsInputGuard.editor === editor &&
    !globalThis.typeOnDocsInputGuard.controller.signal.aborted;

  globalThis.typeOnDocsInputGuard?.controller.abort();
  const controller = new AbortController();
  globalThis.typeOnDocsInputGuard = { id: requestId, frame, editor, controller };
  const stop = event => { if (event.isTrusted) controller.abort(); };
  for (const type of ["pointerdown", "keydown", "compositionstart", "beforeinput", "selectionchange", "focusout"]) {
    for (const target of [document, frame.contentDocument])
      target.addEventListener(type, stop, { capture: true, signal: controller.signal });
  }
  document.defaultView.addEventListener("blur", stop, { signal: controller.signal });
  setTimeout(() => controller.abort(), 12_000);
  return true;
}

export function createNativeDocs(api, { now = Date.now, randomToken = () => crypto.randomUUID().replaceAll("-", "") } = {}) {
  const running = new Set();
  const storageKey = tabId => `typeon-docs-${tabId}`;
  const read = async tabId => (await api.storage.session.get(storageKey(tabId)))[storageKey(tabId)];
  const save = (tabId, record) => api.storage.session.set({ [storageKey(tabId)]: record });

  async function activeDocs() {
    const [tab] = await api.tabs.query({ active: true, lastFocusedWindow: true });
    if (!Number.isInteger(tab?.id) || tab.discarded) return null;
    const window = await api.windows.get(tab.windowId);
    const page = window.focused ? docsPage(tab.url) : null;
    return page && { ...page, tabId: tab.id };
  }

  async function pair() {
    const page = await activeDocs();
    if (!page) return { status: "not-docs" };
    if (running.has(page.tabId)) return { status: "busy" };
    running.add(page.tabId);
    try {
      const code = randomToken();
      const expires = now() + PAIR_WINDOW;
      await save(page.tabId, { code, expires, document: page.documentId });
      return { status: "code", code: `${api.runtime.id}.${code}`, expires };
    } finally {
      running.delete(page.tabId);
    }
  }

  async function message(request, sender) {
    if (!sidebarSender(sender) || !request || !["connect", "apply"].includes(request.type) ||
        !DOC_ID.test(request.documentId ?? ""))
      return { status: "unavailable" };

    const tabId = sender.tab.id;
    if (running.has(tabId)) return { status: "busy" };
    running.add(tabId);
    try {
      const page = await activeDocs();
      const record = await read(tabId);
      if (!record || page?.tabId !== tabId || page.documentId !== request.documentId || record.document !== page.documentId)
        return { status: "unavailable" };
      if (request.type === "connect") {
        if (!record.code || record.code !== request.code || record.expires < now()) return { status: "unavailable" };
        const token = randomToken();
        await save(tabId, { document: page.documentId, token, frame: sender.documentId, origin: sender.origin, used: [] });
        return { status: "connected", token };
      }
      if (!record.token || record.token !== request.token || record.frame !== sender.documentId || record.origin !== sender.origin ||
          typeof request.docsTab !== "string" || !TAB_ID.test(request.docsTab) ||
          (page.tab !== null && page.tab !== request.docsTab) ||
          typeof request.id !== "string" || !TOKEN.test(request.id) ||
          !Number.isSafeInteger(request.issuedAt) || Math.abs(now() - request.issuedAt) > REQUEST_WINDOW ||
          typeof request.text !== "string" || request.text.length > 4096 || /[\p{Cc}\p{Cs}\u2028\u2029]/u.test(request.text))
        return { status: "unavailable" };
      const used = record.used.filter(item => item.expires >= now());
      if (used.length >= 32 || used.some(item => item.id === request.id)) return { status: "unavailable" };
      await save(tabId, { ...record, used: [...used, { id: request.id, expires: now() + REQUEST_WINDOW * 2 }] });
      return await apply(page, request);
    } finally {
      running.delete(tabId);
    }
  }

  async function stillFocused(page, request, arm) {
    const current = await activeDocs();
    if (current?.tabId !== page.tabId || current.url !== page.url || Math.abs(now() - request.issuedAt) > REQUEST_WINDOW)
      return false;
    const [focused] = await api.scripting.executeScript({
      target: { tabId: page.tabId }, func: editorHasFocus, args: [request.id, arm],
    });
    return focused?.result === true;
  }

  async function apply(page, request) {
    const debuggee = { tabId: page.tabId };
    let attached = false;
    let dispatched = false;
    try {
      if (!await stillFocused(page, request, true)) return { status: "focus-changed" };
      await api.debugger.attach(debuggee, "1.3");
      attached = true;
      if (!await stillFocused(page, request, false)) return { status: "focus-changed" };

      dispatched = true;
      if (request.text) {
        await api.debugger.sendCommand(debuggee, "Input.insertText", { text: request.text });
      } else {
        const key = { key: "Delete", code: "Delete", windowsVirtualKeyCode: 46 };
        await api.debugger.sendCommand(debuggee, "Input.dispatchKeyEvent", { ...key, type: "rawKeyDown" });
        await api.debugger.sendCommand(debuggee, "Input.dispatchKeyEvent", { ...key, type: "keyUp" });
      }
      return { status: "dispatched" };
    } catch {
      return { status: dispatched ? "unconfirmed" : "unavailable" };
    } finally {
      if (attached) await api.debugger.detach(debuggee).catch(() => {});
    }
  }

  return { pair, message, storageKey };
}
