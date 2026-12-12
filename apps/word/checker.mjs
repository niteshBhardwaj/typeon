const encode = new TextEncoder();
const decode = new TextDecoder("utf-8", { fatal: true });

// Release a hung load before the 15-second client deadline. Only an
// explicit new request starts a retry, even if the old loader replies late.
export function loadChecker(url, download = fetch, timeoutMs = 12_000) {
  let pending;
  async function start(signal) {
    const response = await download(url, { signal });
    if (!response.ok) throw new Error("Checker unavailable");
    const bytes = await response.arrayBuffer();
    signal.throwIfAborted();
    return openChecker(bytes);
  }
  async function load() {
    const controller = new AbortController();
    let timer;
    try {
      return await Promise.race([
        start(controller.signal),
        new Promise((_, reject) => {
          timer = setTimeout(() => {
            reject(new Error("Checker startup timed out"));
            controller.abort();
          }, timeoutMs);
        }),
      ]);
    } catch (error) {
      pending = undefined;
      throw error;
    } finally {
      clearTimeout(timer);
    }
  }
  return () => pending ??= load();
}

export async function openChecker(bytes) {
  const { instance } = await WebAssembly.instantiate(bytes);
  const wasm = instance.exports;
  const functions = ["checker_abi_version", "checker_wasm_allocate", "checker_wasm_release",
    "checker_create", "checker_analyze", "checker_destroy"];
  if (!(wasm.memory instanceof WebAssembly.Memory) || functions.some(name => typeof wasm[name] !== "function") ||
      wasm.checker_abi_version() !== 1) throw new Error("Unsupported checker interface");

  return request => {
    const input = encode.encode(JSON.stringify(request));
    let slot = 0, inputPointer = 0, outputSlot = 0, handle = 0;
    try {
      slot = wasm.checker_wasm_allocate(4);
      inputPointer = wasm.checker_wasm_allocate(input.length);
      outputSlot = wasm.checker_wasm_allocate(8);
      if (!slot || !inputPointer || !outputSlot) throw new Error("Checker allocation failed");
      if (wasm.checker_create(slot) !== 0) throw new Error("Checker could not start");
      handle = new DataView(wasm.memory.buffer).getUint32(slot, true);
      if (!handle) throw new Error("Checker could not start");
      new Uint8Array(wasm.memory.buffer, inputPointer, input.length).set(input);
      if (wasm.checker_analyze(handle, inputPointer, input.length, outputSlot) !== 0) {
        throw new Error("Checker rejected the request");
      }
      const output = new DataView(wasm.memory.buffer, outputSlot, 8);
      const pointer = output.getUint32(0, true);
      const length = output.getUint32(4, true);
      try {
        return JSON.parse(decode.decode(new Uint8Array(wasm.memory.buffer, pointer, length)));
      } finally {
        wasm.checker_wasm_release(pointer, length);
      }
    } finally {
      if (handle) wasm.checker_destroy(handle);
      if (outputSlot) wasm.checker_wasm_release(outputSlot, 8);
      if (inputPointer) wasm.checker_wasm_release(inputPointer, input.length);
      if (slot) wasm.checker_wasm_release(slot, 4);
    }
  };
}
