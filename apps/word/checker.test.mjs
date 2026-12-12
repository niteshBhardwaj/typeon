import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import test from "node:test";
import { loadChecker } from "./checker.mjs";

test("Wasm startup shares downloads, recovers from HTTP and compilation errors, then stays warm", async () => {
  let calls = 0;
  const load = loadChecker("local", async () => {
    if (++calls === 1) return new Response(null, { status: 503 });
    if (calls === 2) return new Response("invalid wasm");
    return new Response(await readFile(new URL("./dist/writing_engine.wasm", import.meta.url)));
  });
  const first = load();
  assert.equal(first, load());
  await assert.rejects(first, /unavailable/);
  await assert.rejects(load(), WebAssembly.CompileError);
  const check = await load();
  assert.equal(check, await load());
  assert.equal(calls, 3);
});
