import "./policy.js";
import { openChecker } from "./checker.mjs";
import { hostPattern } from "./sites.mjs";

const api = globalThis.browser ?? chrome;
const { allowed, getOrigin, maxLength, readSettings, redactText } = globalThis.TypeOnBrowserPolicy;
let checker;

async function analyze(message, sender) {
  const origin = getOrigin(sender.url);
  if (!sender.tab || sender.frameId !== 0 ||
      !Number.isSafeInteger(message.revision) || typeof message.text !== "string" ||
      message.text.length === 0 || message.text.length > maxLength)
    return null;
  if (!await stillAllowed()) return null;

  checker ??= fetch(api.runtime.getURL("writing_engine.wasm")).then(async response => {
    if (!response.ok) throw new Error("Checker unavailable");
    return openChecker(await response.arrayBuffer());
  });
  const check = await checker;
  const latest = await stillAllowed();
  if (!latest) return null;
  return check({
    schemaVersion: 1, editorId: "browser", paragraphId: "focused",
    revision: message.revision, locale: "en-US", text: redactText(message.text, latest.managed.redact).text,
    preferencesVersion: 1, languageMode: "auto",
  });

  async function stillAllowed() {
    const settings = await readSettings(api);
    return settings.managed.key === message.policyKey && allowed(origin, settings) ? settings : null;
  }
}

api.runtime.onMessage.addListener((message, sender, respond) => {
  if (message?.type !== "typeon-check") return false;
  analyze(message, sender).then(respond, () => respond(null));
  return true;
});

api.permissions.onRemoved.addListener(({ origins }) => {
  if (!origins?.length) return;
  // Disable capture even in scripts already present when an origin permission is revoked.
  api.storage.local.get("allowedOrigins").then(async ({ allowedOrigins = [] }) => {
    const kept = [];
    for (const origin of allowedOrigins) {
      const pattern = hostPattern(origin);
      if (await api.permissions.contains({ origins: [pattern] })) kept.push(origin);
    }
    if (kept.length !== allowedOrigins.length) await api.storage.local.set({ allowedOrigins: kept });
  }).catch(() => {});
});
