export const settingKeys = ["desktopExcluded", "allowedOrigins", "excludedOrigins"];

export function hostPattern(origin) {
  const url = new URL(origin);
  return `${url.protocol}//${url.hostname}/*`;
}

export async function enableOrigin(api, origin, tabId) {
  const settings = await api.storage.local.get(settingKeys);
  if (settings.desktopExcluded !== true) return;
  const pattern = hostPattern(origin);
  const id = "site-" + Array.from(new TextEncoder().encode(pattern), byte =>
    byte.toString(16).padStart(2, "0")).join("");

  const scripts = await api.scripting.getRegisteredContentScripts({ ids: [id] });
  if (!scripts.length) {
    await api.scripting.registerContentScripts([{
      id, matches: [pattern], js: ["policy.js", "content.js"], css: ["marks.css"], allFrames: false,
    }]);
  }
  await api.scripting.insertCSS({ target: { tabId }, files: ["marks.css"] });
  await api.scripting.executeScript({ target: { tabId }, files: ["policy.js", "content.js"] });
  await api.storage.local.set({
    allowedOrigins: [...new Set([...(settings.allowedOrigins ?? []), origin])],
    excludedOrigins: (settings.excludedOrigins ?? []).filter(site => site !== origin),
  });
}

export async function excludeOrigin(api, origin) {
  const settings = await api.storage.local.get(settingKeys);
  await api.storage.local.set({
    allowedOrigins: (settings.allowedOrigins ?? []).filter(site => site !== origin),
    excludedOrigins: [...new Set([...(settings.excludedOrigins ?? []), origin])],
  });
}
