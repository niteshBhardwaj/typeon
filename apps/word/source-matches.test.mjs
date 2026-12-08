import assert from "node:assert/strict";
import test from "node:test";
import { matchSources, SourceScan } from "./source-matches.mjs";

const seeded = "The harbor team reads the tide gauge before opening the western flood gate";
const corpus = { name: "Authorized fixtures", sources: [
  { id: "tidal-guide", text: "A note preceding the quotation. " + seeded + ". A source-only conclusion." },
] };
const paragraph = (text, id = "0") => ({ id, text });
const documentScope = { paragraphs: [paragraph(seeded)], skipped: 0, truncated: false };

test("aligns the original Word and source spans after case, punctuation and spacing changes", () => {
  const original = "THE harbor team reads the tide gauge, before opening the western flood gate";
  const text = "🧭 Draft excerpt: " + original.replace("tide gauge", "tide\n   gauge") + ".";
  const { matches, truncated } = matchSources([paragraph(text, "2")], corpus.sources);
  assert.equal(truncated, false);
  assert.equal(matches.length, 1);
  const [match] = matches;
  assert.equal(match.paragraphId, "2");
  assert.equal(match.sourceId, "tidal-guide");
  assert.equal(match.start, "🧭 Draft excerpt: ".length);
  assert.equal(text.slice(match.start, match.end), original.replace("tide gauge", "tide\n   gauge"));
  assert.equal(corpus.sources[0].text.slice(match.sourceStart, match.sourceEnd), seeded);
});

test("reports repeated occurrences separately and keeps short, unmatched and deleted text out", () => {
  const hidden = { ...paragraph(seeded, "1"), deleted: { start: 0, end: seeded.length } };
  const text = seeded + "; unique text separates the two quotes; " + seeded;
  const { matches, truncated } = matchSources([
    paragraph("An unmatched passage about postcards."), hidden, paragraph(seeded.split(" ").slice(0, 7).join(" "), "2"),
    paragraph(text, "3"),
  ], corpus.sources);
  assert.deepEqual(matches.map(item => [item.paragraphId, item.start]), [["3", 0], ["3", text.lastIndexOf(seeded)]]);
  assert.equal(truncated, false);
});

test("bounds matching work and makes the result limit explicit", () => {
  const { matches, truncated } = matchSources(Array.from({ length: 25 }, (_, index) =>
    paragraph(seeded, String(index))), corpus.sources);
  assert.equal(matches.length, 20);
  assert.equal(truncated, true);
});

test("cancelling capture discards the abandoned document before loading a corpus", async () => {
  let finishCapture;
  let isCurrent;
  const scan = new SourceScan(current => {
    isCurrent = current;
    return new Promise(resolve => { finishCapture = resolve; });
  }, () => assert.fail("Cancelled capture must not load a corpus"), () => assert.fail("Cancelled capture must not match"));
  const pending = scan.scan(() => {});
  assert.equal(isCurrent(), true);
  scan.cancel();
  assert.equal(isCurrent(), false);
  assert.equal(scan.running, false);
  finishCapture(documentScope);
  assert.equal(await pending, null);
});

test("aborts an outstanding corpus request and rejects its late response after a new scan", async () => {
  let finishLoad;
  let signal;
  let loads = 0;
  const scan = new SourceScan(async () => documentScope, request => {
    if (++loads > 1) return corpus;
    signal = request;
    return new Promise(resolve => { finishLoad = resolve; });
  }, matchSources);
  const pending = scan.scan(() => {});
  await Promise.resolve();
  scan.cancel();
  assert.equal(signal.aborted, true);
  const complete = await scan.scan(() => {});
  assert.equal(complete.matches.length, 1);
  finishLoad(corpus);
  assert.equal(await pending, null);
});

test("aborts the matcher and keeps cancellation distinct from a missing library or zero matches", async () => {
  const scan = new SourceScan(async () => documentScope, async () => corpus, (_, __, signal) =>
    new Promise((_, reject) => signal.addEventListener("abort", () => reject(signal.reason), { once: true })));
  const pending = scan.scan(() => {});
  await Promise.resolve();
  await Promise.resolve();
  scan.cancel();
  assert.equal(await pending, null);
  const unavailable = new SourceScan(async () => documentScope, async () => { throw new Error("Library missing"); }, matchSources);
  await assert.rejects(unavailable.scan(() => {}), /Library missing/);
  const unrelated = new SourceScan(async () => ({ paragraphs: [paragraph("A new paragraph.")] }), async () => corpus, matchSources);
  assert.deepEqual((await unrelated.scan(() => {})).matches, []);
});
