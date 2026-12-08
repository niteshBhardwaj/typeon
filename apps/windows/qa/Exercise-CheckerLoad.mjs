import { availableParallelism } from "node:os";
import { readFile } from "node:fs/promises";
import { isMainThread, parentPort, Worker, workerData } from "node:worker_threads";
import { openChecker } from "../../word/checker.mjs";

if (isMainThread) {
  const seconds = Number(process.argv[2] ?? 60);
  if (!Number.isSafeInteger(seconds) || seconds < 1 || seconds > 300) {
    throw new Error("Use a load duration of 1 to 300 seconds.");
  }
  const workers = Math.max(1, Math.min(6, Math.floor(availableParallelism() / 3)));
  const started = new Date();
  const runs = Array.from({ length: workers }, (_, id) => new Promise((resolve, reject) => {
    const worker = new Worker(new URL(import.meta.url), { workerData: { id, seconds } });
    worker.once("message", resolve);
    worker.once("error", reject);
    worker.once("exit", code => {
      if (code !== 0) reject(new Error(`Checker worker stopped with exit code ${code}.`));
    });
  }));
  console.log(JSON.stringify({ started, seconds, workers, results: await Promise.all(runs) }, null, 2));
} else {
  const checker = await openChecker(await readFile(new URL("../../word/dist/writing_engine.wasm", import.meta.url)));
  const fixture = "We was ready for the planned office move. Check teh list of 12 crates before Friday. In the event that Morgan approves the update, send the schedule to the team by 3 p.m. There are two entries for every room.";
  const started = new Date();
  const end = performance.now() + workerData.seconds * 1000;
  let paragraphs = 0;
  let suggestions = 0;
  while (performance.now() < end) {
    const result = checker({
      schemaVersion: 1, editorId: `qa-worker-${workerData.id}`, paragraphId: `synthetic-${paragraphs}`,
      revision: ++paragraphs, locale: "en-US", languageMode: "auto", text: fixture, preferencesVersion: 1,
    });
    suggestions += result.suggestions.length;
  }
  parentPort.postMessage({ paragraphs, suggestions, started, ended: new Date() });
}
