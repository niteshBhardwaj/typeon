"""Stress the packaged x64 checker with synthetic drafts in an isolated Python process."""
import argparse
import ctypes as c
import gc
import hashlib
import json
from pathlib import Path
from time import perf_counter


class Buffer(c.Structure):
    _fields_ = [("data", c.c_void_p), ("size", c.c_size_t)]


class Memory(c.Structure):
    # PROCESS_MEMORY_COUNTERS_EX
    _fields_ = [("cb", c.c_uint32), ("faults", c.c_uint32),
                ("working_set_peak", c.c_size_t), ("working_set", c.c_size_t),
                ("quota_and_pagefile", c.c_size_t * 6), ("private", c.c_size_t)]


def private_bytes():
    gc.collect()
    info = Memory()
    info.cb = c.sizeof(info)
    if not c.windll.psapi.GetProcessMemoryInfo(c.c_void_p(-1), c.byref(info), info.cb):
        raise c.WinError()
    return info.private


def measure(batches, iterations):
    path = (Path(__file__).resolve().parents[1] / "WritingAssistant/bin/Release"
            / "net10.0-windows10.0.19041.0/win-x64/writing_engine.dll")
    dll = c.CDLL(str(path))
    if dll.checker_abi_version() != 1:
        raise RuntimeError("Unexpected checker ABI")
    dll.checker_create.argtypes = [c.POINTER(c.c_void_p)]
    dll.checker_analyze.argtypes = [c.c_void_p, c.c_char_p, c.c_size_t, c.POINTER(Buffer)]
    dll.checker_bytes_free.argtypes = [Buffer]
    dll.checker_bytes_free.restype = None
    dll.checker_destroy.argtypes = [c.c_void_p]
    dll.checker_destroy.restype = None
    texts = ["We was ready. Use teh box.", "The lab is located in Paris.",
             "Nous sommes prêts. We sent the report.", "😀 We have the file.",
             "We review the notes on a weekly basis. " * 12]
    requests = [json.dumps(dict(schemaVersion=1, editorId="stress", paragraphId=str(i),
                                revision=i + 1, preferencesVersion=1, locale="en-US",
                                languageMode="auto", text=text), ensure_ascii=False).encode()
                for i, text in enumerate(texts)]
    expected = {}
    samples = []
    start = perf_counter()
    for batch in range(batches + 1):
        handle = c.c_void_p()
        if dll.checker_create(c.byref(handle)) or not handle.value:
            raise RuntimeError("Checker creation failed")
        try:
            for index in range(iterations):
                key = index % len(requests)
                request = requests[key]
                output = Buffer()
                if dll.checker_analyze(handle, request, len(request), c.byref(output)):
                    raise RuntimeError(f"Analysis failed at {batch}/{index}")
                try:
                    data = c.string_at(output.data, output.size)
                    if key not in expected:
                        result = json.loads(data)
                        if result["revision"] != key + 1 or result["paragraphId"] != str(key):
                            raise RuntimeError("Mismatched response")
                        expected[key] = data
                    if expected[key] != data:
                        raise RuntimeError(f"Unstable response at {batch}/{index}")
                finally:
                    dll.checker_bytes_free(output)
        finally:
            dll.checker_destroy(handle)
        samples.append(private_bytes())
    return dict(sha256=hashlib.sha256(path.read_bytes()).hexdigest(),
                warmup=iterations, measured=batches * iterations,
                elapsedIncludingWarmup=round(perf_counter() - start, 3),
                processPrivateBytes=samples, deltaBytes=samples[-1] - samples[0])


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--batches", type=int, default=20)
    parser.add_argument("--iterations", type=int, default=5000)
    args = parser.parse_args()
    if args.batches < 1 or args.iterations < 5:
        parser.error("Use at least one batch of five checks.")
    print(json.dumps(measure(args.batches, args.iterations), indent=2))
