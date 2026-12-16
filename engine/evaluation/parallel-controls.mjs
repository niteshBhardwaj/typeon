// Offline intervention audit. PUD sentences are not gold correction labels.
import { createHash } from "node:crypto";
import { readFile } from "node:fs/promises";
import { join } from "node:path";
import { openChecker } from "../../apps/word/checker.mjs";

const directory = process.argv[2];
if (!directory) throw new Error("Supply the directory of PUD test files.");
const sha256 = bytes => createHash("sha256").update(bytes).digest("hex");
const wasm = await readFile(new URL("../target/wasm32-unknown-unknown/release/writing_engine.wasm", import.meta.url));
const check = await openChecker(wasm);
const report = { engineSha256: sha256(wasm), languages: {} };
const correctness = new Set(["grammar", "spelling", "punctuation"]);
for (const code of "cs de en es fi fr hi id it ja ko pl pt sv tr".split(" ")) {
  const bytes = await readFile(join(directory, code + "_pud-ud-test.conllu"));
  const blocks = new TextDecoder("utf-8", { fatal: true }).decode(bytes).trim().split(/\r?\n\r?\n/);
  const ids = new Set();
  const stats = { sha256: sha256(bytes), total: blocks.length, detected: {}, flagged: 0, clarity: 0, rules: {} };
  if (blocks.length !== 1000) throw new Error("Incomplete split for " + code);
  for (const block of blocks) {
    const id = /^# sent_id = (.+)$/m.exec(block)?.[1];
    const text = /^# text = (.+)$/m.exec(block)?.[1];
    if (!id || ids.has(id) || !text?.trim()) throw new Error("Invalid sentence in " + code);
    ids.add(id);
    const { language, suggestions } = check({ schemaVersion: 1, editorId: "pud",
      paragraphId: code + "-" + ids.size, revision: ids.size, locale: "en-US",
      languageMode: "auto", preferencesVersion: 1, text });
    stats.detected[language] = (stats.detected[language] ?? 0) + 1;
    if (suggestions.some(s => correctness.has(s.category))) stats.flagged++;
    if (suggestions.some(s => s.category === "clarity")) stats.clarity++;
    let end = 0;
    for (const s of suggestions) {
      if (s.start < end || s.end <= s.start || s.end > text.length ||
          text.slice(s.start, s.end) !== s.original) throw new Error("Invalid span in " + code + " " + id);
      end = s.end;
      if (correctness.has(s.category)) stats.rules[s.ruleId] = (stats.rules[s.ruleId] ?? 0) + 1;
    }
  }
  report.languages[code] = stats;
}
console.log(JSON.stringify(report, null, 2));
