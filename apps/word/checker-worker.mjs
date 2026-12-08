import { openChecker } from "./checker.mjs";

const checker = fetch(new URL("./writing_engine.wasm", import.meta.url)).then(async response => {
  if (!response.ok) throw new Error("Checker was unavailable");
  return openChecker(await response.arrayBuffer());
});

self.onmessage = async ({ data: { id, request } }) => {
  try {
    self.postMessage({ id, result: (await checker)(request) });
  } catch {
    self.postMessage({ id, error: "The local writing checker is unavailable." });
  }
};
