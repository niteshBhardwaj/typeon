const encode = new TextEncoder();
const decode = new TextDecoder("utf-8", { fatal: true });

// Share an in-flight download, but let the next explicit check retry a failed load.
export function loadChecker(url, download = fetch) {
  let pending;
  return () => pending ??= download(url).then(async response => {
    if (!response.ok) throw new Error("Checker unavailable");
    return openChecker(await response.arrayBuffer());
  }).catch(error => {
    pending = undefined;
    throw error;
  });
}

export async function openChecker(bytes) {
  const { instance } = await WebAssembly.instantiate(bytes);
  const wasm = instance.exports;
  if (wasm.checker_abi_version() !== 1) throw new Error("Unsupported checker interface");

  return request => {
    const input = encode.encode(JSON.stringify(request));
    const slot = wasm.checker_wasm_allocate(4);
    const inputPointer = wasm.checker_wasm_allocate(input.length);
    const outputSlot = wasm.checker_wasm_allocate(8);
    let handle = 0;
    try {
      if (wasm.checker_create(slot) !== 0) throw new Error("Checker could not start");
      handle = new DataView(wasm.memory.buffer).getUint32(slot, true);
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
      wasm.checker_wasm_release(outputSlot, 8);
      wasm.checker_wasm_release(inputPointer, input.length);
      wasm.checker_wasm_release(slot, 4);
    }
  };
}
