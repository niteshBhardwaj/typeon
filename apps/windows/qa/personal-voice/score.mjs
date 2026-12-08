import { createHash } from "node:crypto";
import { readFile, writeFile } from "node:fs/promises";
import { join } from "node:path";

const [directory] = process.argv.slice(2);
const read = name => readFile(join(directory, name), "utf8");
const packet = await read("blind-pairs.json");
const digest = createHash("sha256").update(packet).digest("hex");
const { packetSha256, assessments, reviewer } = JSON.parse(await read("blind-scores.json"));
const drafts = JSON.parse(packet);
if (packetSha256 !== digest || drafts.length !== 6 || assessments.length !== drafts.length ||
    new Set(assessments.map(row => row.id)).size !== drafts.length || !reviewer) {
  throw new Error("The recorded scores must match the full blind packet before revealing the audiences.");
}
for (const draft of drafts) {
  const assessment = assessments.find(row => row.id === draft.id);
  if (!assessment || !["A", "B", "tie"].includes(assessment.conversational) ||
      typeof assessment.factsA !== "boolean" || typeof assessment.factsB !== "boolean" || !assessment.notes) {
    throw new Error(`Missing blind assessment for ${draft.id}.`);
  }
}

const reveal = JSON.parse(await read("reveal.json"));
const results = drafts.map(draft => {
  const routes = reveal.find(row => row.id === draft.id);
  const assessment = assessments.find(row => row.id === draft.id);
  if (![routes?.a, routes?.b].includes("Message") || ![routes?.a, routes?.b].includes("Document"))
    throw new Error(`Missing audience mapping for ${draft.id}.`);
  const result = assessment.conversational === "tie" ? "tie" :
    routes[assessment.conversational.toLowerCase()] === "Message" ? "correct" : "reversed";
  return { ...draft, assessment, routes: { A: routes.a, B: routes.b }, result };
});
const summary = {
  reviewer, blindPacketSha256: digest,
  pairs: results.length,
  acceptedPreviews: drafts.flatMap(draft => draft.candidates).filter(candidate => candidate.text && !candidate.failure).length,
  factPasses: assessments.reduce((count, row) => count + Number(row.factsA) + Number(row.factsB), 0),
  orderedCorrectly: results.filter(row => row.result === "correct").length,
  ties: results.filter(row => row.result === "tie").length,
  reversed: results.filter(row => row.result === "reversed").length,
};
const passed = summary.acceptedPreviews === 12 && summary.factPasses === 12 && summary.orderedCorrectly >= 5 && summary.reversed === 0 &&
  drafts.filter(row => row.kind === "message").length === 3 && drafts.filter(row => row.kind === "document").length === 3;
await writeFile(join(directory, "unblinded-results.json"), JSON.stringify({ ...summary, passed, results }, null, 2) + "\n");
console.log(JSON.stringify({ ...summary, passed }, null, 2));
if (!passed) process.exitCode = 1;
