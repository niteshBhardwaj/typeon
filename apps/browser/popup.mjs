import { enableOrigin, excludeOrigin, hostPattern } from "./sites.mjs";

const api = globalThis.browser ?? chrome;
const { getOrigin, allowed, managedAllows, readSettings } = globalThis.TypeOnBrowserPolicy;
const [tab] = await api.tabs.query({ active: true, currentWindow: true });
const origin = getOrigin(tab?.url);
const desktop = document.querySelector("#desktop");
const enable = document.querySelector("#enable");
const exclude = document.querySelector("#exclude");
const status = document.querySelector("#status");
document.querySelector("#origin").textContent = origin ?? "This page is unavailable for review.";

async function refresh() {
  const settings = await readSettings(api);
  const organizationAllows = origin && managedAllows(origin, settings.managed);
  desktop.checked = settings.desktopExcluded === true;
  enable.disabled = !organizationAllows || !desktop.checked || allowed(origin, settings);
  exclude.disabled = !origin || settings.excludedOrigins?.includes(origin) === true;
  status.textContent = origin && !organizationAllows ? "Checking is off on this site under your organization policy." :
    allowed(origin, settings) ? "Checking is enabled on this site." :
    settings.excludedOrigins?.includes(origin) ? "This site is excluded." :
      desktop.checked ? "Checking is off on this site." : "Exclude this browser in TypeOn for Windows first.";
}

desktop.addEventListener("change", async () => {
  await api.storage.local.set({ desktopExcluded: desktop.checked });
  await refresh();
});

enable.addEventListener("click", async () => {
  if (!origin || !managedAllows(origin, (await readSettings(api)).managed)) {
    await refresh();
    return;
  }
  const pattern = hostPattern(origin);
  try {
    if (!await api.permissions.request({ origins: [pattern] })) {
      status.textContent = "Site access was declined.";
      return;
    }
    await enableOrigin(api, origin, tab.id);
    await refresh();
  } catch {
    // Keep the site unavailable when the browser prevents script injection.
    await excludeOrigin(api, origin);
    status.textContent = "This page could not be enabled.";
  }
});

exclude.addEventListener("click", async () => {
  await excludeOrigin(api, origin);
  await refresh();
});
await refresh();
