import "./policy.js";
import { loadChecker } from "./checker.mjs";
import { enableOrigin, hostPattern, removeRevokedOrigins } from "./sites.mjs";

const api = globalThis.browser ?? chrome;
const { allowed, getOrigin, maxLength, readSettings, redactText } = globalThis.TypeOnBrowserPolicy;
const checker = loadChecker(api.runtime.getURL("writing_engine.wasm"));

async function handle(message, sender) {
  const origin = getOrigin(sender.url);
  if (!origin || !sender.tab || sender.frameId !== 0) return null;
  if (message.type === "typeon-access") return !!await stillAllowed();
  if (!Number.isSafeInteger(message.revision) || typeof message.text !== "string" ||
      message.text.length === 0 || message.text.length > maxLength)
    return null;
  if (!await stillAllowed()) return null;

  const check = await checker();
  const latest = await stillAllowed();
  if (!latest) return null;
  return check({
    schemaVersion: 1, editorId: "browser", paragraphId: "focused",
    revision: message.revision, locale: "en-US", text: redactText(message.text, latest.managed.redact).text,
    preferencesVersion: 1, languageMode: "auto",
  });

  async function stillAllowed() {
    const settings = await readSettings(api);
    if (settings.managed.key !== message.policyKey || !allowed(origin, settings)) return null;
    // A saved origin can outlive its host grant if cleanup is delayed or fails.
    return await api.permissions.contains({ origins: [hostPattern(origin)] }) ? settings : null;
  }
}

// Chromium can destroy the toolbar popup when it shows a permission dialog.
// Keep the request and the matching decision together in the worker. Never
// treat an unrelated permissions.onAdded event as consent for a specific port.
async function enableFromPopup({ origin, tabId, excluded }, sender) {
  if (sender.id !== api.runtime.id || sender.url !== api.runtime.getURL("popup.html") ||
      !origin || getOrigin(origin) !== origin || !Number.isSafeInteger(tabId) || tabId < 0 ||
      typeof excluded !== "boolean") return "invalid";
  let current = true;
  const invalidate = () => { current = false; };
  const changed = (changes, area) => {
    const keys = area === "local" ? TypeOnBrowserPolicy.settingKeys :
      area === "managed" ? TypeOnBrowserPolicy.managedKeys : [];
    if (keys.some(key => Object.hasOwn(changes, key))) invalidate();
  };
  api.storage.onChanged.addListener(changed);
  api.permissions.onRemoved.addListener(invalidate);
  try {
    // Start synchronously while the forwarded click gesture is active.
    if (!await api.permissions.request({ origins: [hostPattern(origin)] })) return "declined";
    if (!current) return "changed";
    return await TypeOnBrowserPolicy.withDeadline(
      enableOrigin(api, origin, tabId, excluded, () => current)) ? "enabled" : "changed";
  } finally {
    invalidate();
    api.storage.onChanged.removeListener(changed);
    api.permissions.onRemoved.removeListener(invalidate);
  }
}

api.runtime.onMessage.addListener((message, sender, respond) => {
  if (message?.type === "typeon-enable") {
    enableFromPopup(message, sender).then(respond, () => respond("failed"));
    return true;
  }
  if (message?.type !== "typeon-check" && message?.type !== "typeon-access") return false;
  handle(message, sender).then(respond, () => respond(null));
  return true;
});

api.permissions.onRemoved.addListener(({ origins }) => {
  if (!origins?.length) return;
  // Disable capture even in scripts already present when an origin permission is revoked.
  removeRevokedOrigins(api).catch(() => {});
});
