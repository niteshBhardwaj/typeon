export const settingKeys = ["desktopExcluded", "allowedOrigins", "excludedOrigins"];

export function hostPattern(origin) {
  const url = new URL(origin);
  return `${url.protocol}//${url.hostname}/*`;
}

export async function enableOrigin(api, origin, tabId, wasExcluded, stillCurrent) {
  const { getOrigin, managedAllows, readSettings } = globalThis.TypeOnBrowserPolicy;
  const pattern = hostPattern(origin);
  async function eligibleSettings() {
    if (!stillCurrent()) return null;
    const [tab] = await api.tabs.query({ active: true, currentWindow: true });
    if (tab?.id !== tabId || getOrigin(tab?.url) !== origin ||
        !await api.permissions.contains({ origins: [pattern] })) return null;
    const settings = await readSettings(api);
    if (!stillCurrent() || settings.desktopExcluded !== true || !managedAllows(origin, settings.managed) ||
        !!settings.excludedOrigins?.includes(origin) !== wasExcluded) return null;
    return settings;
  }
  // Compare with the decision displayed before the browser prompt opened.
  if (!await eligibleSettings()) return false;
  const id = "site-" + Array.from(new TextEncoder().encode(pattern), byte =>
    byte.toString(16).padStart(2, "0")).join("");

  const scripts = await api.scripting.getRegisteredContentScripts({ ids: [id] });
  if (!stillCurrent()) return false;
  if (!scripts.length) {
    await api.scripting.registerContentScripts([{
      id, matches: [pattern], js: ["policy.js", "content.js"], css: ["marks.css"], allFrames: false,
    }]);
  }
  if (!stillCurrent()) return false;
  await api.scripting.insertCSS({ target: { tabId }, files: ["marks.css"] });
  if (!stillCurrent()) return false;
  await api.scripting.executeScript({ target: { tabId }, files: ["policy.js", "content.js"] });
  // Never restore a stale list over a newer exclusion or a permission change.
  const settings = await eligibleSettings();
  if (!settings) return false;
  await api.storage.local.set({
    allowedOrigins: [...new Set([...(settings.allowedOrigins ?? []), origin])],
    excludedOrigins: (settings.excludedOrigins ?? []).filter(site => site !== origin),
  });
  return true;
}

export async function excludeOrigin(api, origin, timeoutMs) {
  const { withDeadline } = globalThis.TypeOnBrowserPolicy;
  const settings = await withDeadline(api.storage.local.get(settingKeys), timeoutMs);
  await withDeadline(api.storage.local.set({
    allowedOrigins: (settings.allowedOrigins ?? []).filter(site => site !== origin),
    excludedOrigins: [...new Set([...(settings.excludedOrigins ?? []), origin])],
  }), timeoutMs);
}

export async function removeRevokedOrigins(api) {
  const { allowedOrigins = [] } = await api.storage.local.get("allowedOrigins");
  const revoked = new Set();
  for (const origin of allowedOrigins) {
    if (!await api.permissions.contains({ origins: [hostPattern(origin)] })) revoked.add(origin);
  }
  if (!revoked.size) return;
  const latest = await api.storage.local.get(settingKeys);
  const kept = (latest.allowedOrigins ?? []).filter(origin =>
    !revoked.has(origin) && !latest.excludedOrigins?.includes(origin));
  if (kept.length !== latest.allowedOrigins?.length)
    await api.storage.local.set({ allowedOrigins: kept });
}
