import assert from "node:assert/strict";
import { mkdtemp, readFile, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import test from "node:test";
import { loadSourceLibrary } from "./index.mjs";

const fixture = new URL("../../fixtures/source-matches/authorized-corpus.json", import.meta.url);

test("formats APA 7, MLA 9 and Chicago 18 references and citations from the same metadata", async () => {
  const library = await loadSourceLibrary(fixture);
  const source = library.source("tidal-field-guide");
  const { apa, mla, chicago } = source.citations;
  assert.deepEqual(source.missing, []);
  assert.equal(apa.text.reference, "Rivera, A. (2024, May 9). A field guide to the tidal station. Harbor Field Notes. " + source.url);
  assert.equal(apa.text.inline, "(Rivera, 2024)");
  assert.match(apa.html.reference, /<i>A field guide to the tidal station<\/i>/);
  assert.equal(mla.text.reference, "Rivera, Avery. “A Field Guide to the Tidal Station.” Harbor Field Notes, 9 May 2024, " + source.url + ".");
  assert.equal(mla.text.inline, "(Rivera)");
  assert.match(mla.html.reference, /<i>Harbor Field Notes<\/i>/);
  assert.equal(chicago.text.reference, "Rivera, Avery. “A Field Guide to the Tidal Station.” Harbor Field Notes, May 9, 2024. " + source.url + ".");
  assert.equal(chicago.text.inline, "Avery Rivera, “A Field Guide to the Tidal Station,” Harbor Field Notes, May 9, 2024, " + source.url + ".");
});

test("preserves metadata gaps and formats the reference without inventing names, years or retrieval dates", async () => {
  const source = (await loadSourceLibrary(fixture)).source("sandbar-memo");
  const { apa, mla, chicago } = source.citations;
  assert.deepEqual(source.missing, ["author", "date"]);
  assert.equal(apa.text.reference, "Sandbar observation memo. (n.d.). Harbor Field Notes. " + source.url);
  assert.equal(apa.text.inline, "(Sandbar Observation Memo, n.d.)");
  assert.equal(mla.text.reference, "“Sandbar Observation Memo.” Harbor Field Notes, " + source.url + ".");
  assert.equal(chicago.text.inline, "“Sandbar Observation Memo,” Harbor Field Notes, " + source.url + ".");
});

test("rejects unapproved entries, duplicate IDs, unsafe links, impossible dates and oversized corpora", async () => {
  const directory = await mkdtemp(join(tmpdir(), "typeon-source-library-"));
  const file = join(directory, "corpus.json");
  try {
    const sample = JSON.parse(await readFile(fixture, "utf8"));
    for (const [change, message] of [
      [input => { delete input.sources[0].rights; }, /authorization statement/],
      [input => { input.sources[1].id = input.sources[0].id; }, /unique ID/],
      [input => { input.sources[0].item.URL = "javascript:alert(1)"; }, /HTTPS/],
      [input => { input.sources[0].item.issued["date-parts"] = [[2023, 2, 29]]; }, /date-parts/],
    ]) {
      const input = structuredClone(sample);
      change(input);
      await writeFile(file, JSON.stringify(input));
      await assert.rejects(loadSourceLibrary(file), message);
    }
    await writeFile(file, "x".repeat(512 * 1024 + 1));
    await assert.rejects(loadSourceLibrary(file), /exceeds 512 KiB/);
  } finally {
    await rm(directory, { recursive: true, force: true });
  }
});
