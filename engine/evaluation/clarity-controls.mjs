// ASSET contains sentence rewrites, not labels for individual clarity suggestions.
import { createHash } from "node:crypto";
import { readFile } from "node:fs/promises";
import { join } from "node:path";
import { openChecker } from "../../apps/word/checker.mjs";
import { apply, distance } from "./jfleg/evaluate.mjs";

const directory = process.argv[2];
if (!directory) throw new Error("Supply the directory of ASSET files.");
const wasm = await readFile(new URL("../target/wasm32-unknown-unknown/release/writing_engine.wasm", import.meta.url));
const check = await openChecker(wasm);
const report = { engineSha256: createHash("sha256").update(wasm).digest("hex") };
for (const [split, count] of [["test", 359], ["valid", 2000]]) {
  const fields = ["orig", ...Array.from({ length: 10 }, (_, i) => "simp." + i)];
  const digest = createHash("sha256");
  const [source, ...refs] = await Promise.all(fields.map(async field => {
    const file = "asset." + split + "." + field;
    const data = await readFile(join(directory, file));
    const lines = new TextDecoder("utf-8", { fatal: true }).decode(data).trimEnd().split(/\r?\n/);
    if (lines.length !== count || lines.some(line => !line.trim())) throw new Error("Check alignment in " + file);
    return lines;
  }));
  for (const lines of [source, ...refs]) digest.update(lines.join("\n") + "\n");
  const stats = { inputSha256: digest.digest("hex"), count, changed: 0, closer: 0, equal: 0, farther: 0, exact: 0 };
  for (const [index, text] of source.entries()) {
    const result = check({ schemaVersion: 1, editorId: "asset", paragraphId: String(index + 1),
      revision: index + 1, locale: "en-US", languageMode: "auto", preferencesVersion: 1, text });
    const output = apply(text, result.suggestions.filter(s => s.category === "clarity"));
    if (output === text) continue;
    stats.changed++;
    const nearest = sentence => Math.min(...refs.map(lines => distance(sentence, lines[index])));
    const before = nearest(text);
    const after = nearest(output);
    if (after === 0) stats.exact++;
    if (after === before) stats.equal++;
    else if (after < before) stats.closer++;
    else stats.farther++;
  }
  report[split] = stats;
}
console.log(JSON.stringify(report, null, 2));
