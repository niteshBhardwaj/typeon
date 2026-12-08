import { readdir, readFile, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { estimateText } from "./estimate.mjs";
import { openAiTextModel } from "./model.mjs";

const [modelPath, benchmarkPath, output, supplement] = process.argv.slice(2);
if (!modelPath || !benchmarkPath || !output) throw new Error("Pass a model directory, benchmark directory, output and optional supplement.");
const model = await openAiTextModel(modelPath);
const cases = [];
const rows = [];
try {
  for (const file of (await readdir(benchmarkPath)).filter(name => name.endsWith(".jsonl")).sort()) {
    const samples = (await readFile(join(benchmarkPath, file), "utf8")).trim().split("\n").map(line => JSON.parse(line));
    for (const sample of samples) {
      cases.push({ id: sample.id, group: file.replace(".jsonl", ""), genre: sample.genre,
        expected: file.startsWith("human_") ? "human" : "ai", paragraphs: [sample.text] });
    }
  }
  if (supplement) cases.push(...JSON.parse(await readFile(supplement, "utf8")));
  for (const { id, group, genre, expected, paragraphs } of cases) {
    const result = await estimateText(paragraphs, model);
    rows.push({ id, group, genre, expected, ...result });
  }
  const grouped = Map.groupBy(rows, row => row.group);
  const counts = Object.fromEntries(Array.from(grouped, ([group, items]) => [group, {
    cases: items.length,
    scored: items.filter(item => item.assessedWords > 0).length,
    flagged: items.filter(item => item.windows.stronger > 0).length,
    uncertain: items.filter(item => item.label === "uncertain").length,
    mixed: items.filter(item => item.label === "mixed").length,
    abstained: items.filter(item => item.label === "abstained").length,
  }]));
  await writeFile(output, JSON.stringify({ counts, rows }, null, 2) + "\n");
  console.log(JSON.stringify(counts, null, 2));
} finally {
  await model.close();
}
