// Simulated WordApi 1.4 with no account or document access.
import { FakeWord } from "./fake-word.mjs";

globalThis.Word = new FakeWord(["We was ready."]);
globalThis.Office = {
  HostType: { Word: "Word" }, PlatformType: { OfficeOnline: "web" },
  DocumentMode: { ReadWrite: "readWrite", ReadOnly: "readOnly" },
  EventType: { DocumentSelectionChanged: "change" },
  context: { requirements: { isSetSupported: (name, version) => name === "WordApi" && version === "1.4" },
    document: { mode: "readWrite", addHandlerAsync(_event, changed) { Word.selectionChanged = changed; } } },
  onReady: callback => callback({ host: "Word", platform: location.hash === "#web" ? "web" : "desktop" }),
};
