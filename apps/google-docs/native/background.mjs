import { createNativeDocs } from "./native-docs.mjs";

const native = createNativeDocs(chrome);

chrome.runtime.onMessage.addListener((message, sender, respond) => {
  if (message?.type !== "typeon-docs-pair" || sender.url !== chrome.runtime.getURL("popup.html")) return false;
  native.pair().then(respond, () => respond({ status: "unavailable" }));
  return true;
});

chrome.runtime.onMessageExternal.addListener((message, sender, respond) => {
  native.message(message, sender).then(respond, () => respond({ status: "unavailable" }));
  return true;
});

chrome.tabs.onRemoved.addListener(tabId => {
  void chrome.storage.session.remove(native.storageKey(tabId)).catch(() => {});
});
