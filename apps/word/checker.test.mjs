import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import test from "node:test";
import { loadChecker, openChecker } from "./checker.mjs";

test("packaged Wasm startup shares downloads, recovers from HTTP and compilation errors, then stays warm", async () => {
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

// Real linear memory and a simulated ABI isolate the JS bridge from the
// packaged Rust checker. Growing memory invalidates previously created views.
function bridge(t) {
  const live = new Map();
  const memory = new WebAssembly.Memory({ initial: 1 });
  let next = 16;
  function allocate(length) {
    const address = next;
    live.set(address, length);
    next += Math.ceil(length / 8) * 8;
    return address;
  }
  const state = { live, handles: 0 };
  const api = {
    memory, checker_abi_version: () => 1,
    checker_wasm_allocate(length) {
      if (state.failAt === live.size + 1) throw new WebAssembly.RuntimeError("allocation failed");
      return allocate(length);
    },
    checker_wasm_release(address, length) {
      assert.equal(live.get(address), length);
      assert.ok(live.delete(address));
    },
    checker_create(slot) {
      if (state.createError) return 1;
      new DataView(memory.buffer).setUint32(slot, 7, true);
      state.handles++;
      return 0;
    },
    checker_destroy(handle) { assert.equal(handle, 7); state.handles--; },
    checker_analyze(handle, address, length, output) {
      assert.equal(handle, 7);
      if (state.reject) return 2;
      const bytes = new Uint8Array(memory.buffer, address, length).slice();
      state.request = JSON.parse(new TextDecoder().decode(bytes));
      memory.grow(1);
      const reply = state.reply ?? bytes;
      const start = allocate(reply.length);
      new Uint8Array(memory.buffer, start, reply.length).set(reply);
      const view = new DataView(memory.buffer);
      view.setUint32(output, start, true);
      view.setUint32(output + 4, reply.length, true);
      return 0;
    },
  };
  t.mock.method(WebAssembly, "instantiate", async () => ({ instance: { exports: api } }));
  return Object.assign(state, { api });
}

test("an incomplete checker interface does not poison the cached startup promise", async t => {
  const { api } = bridge(t);
  const realRelease = api.checker_wasm_release;
  delete api.checker_wasm_release;
  let calls = 0;
  const load = loadChecker("fixture", async () => { calls++; return new Response("fixture"); });
  await assert.rejects(load(), /interface/);
  api.checker_wasm_release = realRelease;
  assert.deepEqual((await load())({ text: "Ready" }), { text: "Ready" });
  assert.equal(calls, 2);
});

test("checker bridge releases each allocation on traps, rejected requests and broken output", async t => {
  const state = bridge(t);
  const check = await openChecker(new Uint8Array());
  const request = { revision: 41, text: "😀 Cafe\u0301 你好" };
  for (const failure of [{ reject: true }, { createError: true }, { reply: Uint8Array.of(255) },
    { reply: new TextEncoder().encode("{") }, { failAt: 1 }, { failAt: 2 }, { failAt: 3 }]) {
    Object.assign(state, failure);
    assert.throws(() => check(request));
    assert.equal(state.handles, 0);
    assert.equal(state.live.size, 0, JSON.stringify(failure));
    for (const key of Object.keys(failure)) delete state[key];
    assert.deepEqual(check(request), request);
    assert.deepEqual(state.request, request);
    assert.equal(state.handles, 0);
    assert.equal(state.live.size, 0);
  }
});

test("a stalled checker load releases every waiter and late completion cannot replace the retry", { timeout: 2000 }, async t => {
  bridge(t);
  const delayed = Promise.withResolvers();
  let firstSignal, calls = 0;
  const load = loadChecker("fixture", async (_, options) => {
    if (++calls === 1) {
      firstSignal = options?.signal;
      return delayed.promise;
    }
    return new Response("retry");
  }, 20);
  const first = load();
  assert.equal(load(), first);
  await assert.rejects(first, /timed out/);
  assert.equal(firstSignal.aborted, true);
  const retry = await load();
  delayed.resolve(new Response("late", { status: 503 }));
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(await load(), retry);
  assert.equal(calls, 2);
});
