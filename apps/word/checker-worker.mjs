import { loadChecker } from "./checker.mjs";

const checker = loadChecker(new URL("./writing_engine.wasm", import.meta.url));

self.onmessage = async ({ data: { id, request } }) => {
  try {
    self.postMessage({ id, result: (await checker())(request) });
  } catch {
    self.postMessage({ id, error: "The local writing checker is unavailable." });
  }
};
