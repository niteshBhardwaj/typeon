import { enableOrigin, excludeOrigin, hostPattern } from "./sites.mjs";

export async function connectPopup(api, document, timeoutMs) {
  const { getOrigin, allowed, managedAllows, readSettings, settingKeys, managedKeys, withDeadline } = globalThis.TypeOnBrowserPolicy;
  const waitFor = pending => withDeadline(pending, timeoutMs);
  const desktop = document.querySelector("#desktop");
  const enable = document.querySelector("#enable");
  const exclude = document.querySelector("#exclude");
  const retry = document.querySelector("#retry");
  const status = document.querySelector("#status");
  const site = document.querySelector("#origin");
  let tab, origin, excluded, granted, busy = false, version = 0;

  function lock(message) {
    busy = true;
    desktop.disabled = enable.disabled = exclude.disabled = true;
    retry.hidden = true;
    status.textContent = message;
  }

  async function refresh(message = "") {
    lock("Checking site preferences…");
    const current = version;
    try {
      [tab] = await waitFor(api.tabs.query({ active: true, currentWindow: true }));
      origin = getOrigin(tab?.url);
      site.textContent = origin ?? "This page is unavailable for review.";
      const settings = await waitFor(readSettings(api));
      const permitted = origin && managedAllows(origin, settings.managed);
      const authorized = allowed(origin, settings) &&
        await waitFor(api.permissions.contains({ origins: [hostPattern(origin)] }));
      const enabled = authorized && origin === await waitFor(
        api.tabs.sendMessage(tab.id, { type: "typeon-ready" }, { frameId: 0 })).catch(() => null);
      const disconnected = authorized && !enabled;
      // The first popup may have closed during the browser prompt. A host
      // grant alone never opts a port into checking.
      granted = !enabled && permitted && settings.desktopExcluded === true &&
        (await waitFor(api.permissions.getAll())).origins?.includes(hostPattern(origin));
      if (version !== current) return await refresh(message);
      desktop.checked = settings.desktopExcluded === true;
      desktop.disabled = false;
      enable.disabled = !permitted || !desktop.checked || enabled;
      const firefox = !!api.runtime?.getManifest().browser_specific_settings?.gecko;
      excluded = settings.excludedOrigins?.includes(origin) === true;
      enable.textContent = disconnected ? "Reconnect checker" :
        firefox && granted && !excluded ? "Finish enabling this site" : "Enable this site";
      exclude.disabled = !origin || excluded;
      status.textContent = message || (!origin ? "Open a regular web page to enable checking." :
        !permitted ? "Checking is off on this site under your organization policy." :
        enabled ? "Checking is enabled on this site." :
        disconnected ? "This site is enabled, but the checker is unavailable in this tab. Reconnect or reload the page." :
        excluded ? "This site is excluded." :
        firefox && granted ? "Browser access granted. Checking is off until you finish enabling this site." :
        firefox && desktop.checked ? "After allowing access, reopen TypeOn to confirm checking is on." :
        desktop.checked && granted ? "Browser access granted. Choose Enable this site to start checking here." :
        desktop.checked ? "Checking is off on this site." : "Exclude this browser in TypeOn for Windows first.");
    } catch {
      status.textContent = "Couldn't read site preferences. Try again.";
      retry.hidden = false;
    } finally {
      busy = false;
    }
  }

  function changed() {
    version++;
    if (!busy) return refresh();
  }
  api.storage.onChanged.addListener((changes, area) => {
    const keys = area === "local" ? settingKeys : area === "managed" ? managedKeys : [];
    if (keys.some(key => Object.hasOwn(changes, key))) return changed();
  });
  api.permissions.onRemoved.addListener(({ origins }) => {
    if (origins?.length) return changed();
  });

  async function save(action, progress, failure) {
    lock(progress);
    let message;
    try {
      message = await action();
    } catch {
      // A late activation must fail its next stillCurrent check.
      version++;
      message = failure;
    }
    await refresh(message);
  }

  desktop.addEventListener("change", () => {
    if (busy || desktop.disabled) return;
    return save(() => waitFor(api.storage.local.set({ desktopExcluded: desktop.checked })),
      "Saving preferences…", "Couldn't save the desktop setting. Try again.");
  });
  enable.addEventListener("click", () => {
    if (busy || enable.disabled || !origin) return;
    const current = version;
    return save(async () => {
      if (api.runtime?.getManifest().background?.service_worker) {
        const result = await api.runtime.sendMessage({ type: "typeon-enable", origin, tabId: tab.id, excluded });
        if (result === "enabled") return;
        if (result === "declined") return "Site access was declined.";
        if (result === "changed") return "The page or permissions changed. Review the site before enabling it.";
        throw new Error("Site activation failed");
      }
      // Start the permission request in the click handler, before any asynchronous reads.
      // Firefox can close this popup while prompting. On a return visit reuse
      // the saved host grant. enableOrigin rechecks the tab, permission and policy.
      if (!granted && !await api.permissions.request({ origins: [hostPattern(origin)] }))
        return "Site access was declined.";
      if (!await waitFor(enableOrigin(api, origin, tab.id, excluded, () => current === version)))
        return "The page or permissions changed. Review the site before enabling it.";
    }, "Waiting for site access…", "Couldn't enable this page. Check site access and try again.");
  });
  exclude.addEventListener("click", () => {
    if (busy || exclude.disabled || !origin) return;
    return save(() => excludeOrigin(api, origin, timeoutMs), "Excluding this site…",
      "Couldn't save the exclusion. Checking may still be on. Try again.");
  });
  retry.addEventListener("click", () => { if (!busy) return refresh(); });
  await refresh();
}

if (globalThis.document) await connectPopup(globalThis.browser ?? chrome, document);
