// Minimal WordApi 1.4 cursor selection, with no account or document access.
const paragraph = {
  parentBody: { type: "MainDoc", load() {} },
  isNullObject: false, load() {}, track() {}, untrack() {},
  getRange: () => ({ getReviewedText: () => ({ value: "We was ready." }) }),
  getPreviousOrNullObject: () => null, getNextOrNullObject: () => null,
};
globalThis.Office = {
  HostType: { Word: "Word" }, PlatformType: { OfficeOnline: "web" },
  EventType: { DocumentSelectionChanged: "change" },
  context: { requirements: { isSetSupported: (name, version) => name === "WordApi" && version === "1.4" },
    document: { addHandlerAsync() {} } },
  onReady: callback => callback({ host: "Word", platform: "desktop" }),
};
globalThis.Word = {
  run: (...args) => args.at(-1)({ sync: async () => {}, document: {
    getSelection: () => ({ paragraphs: { getFirstOrNullObject: () => paragraph } }),
  } }),
};
