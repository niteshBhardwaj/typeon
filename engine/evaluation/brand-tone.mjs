import { createHash } from "node:crypto";
import { readFile } from "node:fs/promises";
import { openChecker } from "../../apps/word/checker.mjs";

const [engine, fixture, corpus] = await Promise.all([
  readFile(new URL("../../apps/word/dist/writing_engine.wasm", import.meta.url)),
  readFile(new URL("../../fixtures/style-guides/task-39.json", import.meta.url)),
  readFile(new URL("../../fixtures/style-guides/brand-tone-review.jsonl", import.meta.url)),
]);
const { alpha, beta } = JSON.parse(fixture);
const checker = await openChecker(engine);
const cases = corpus.toString("utf8").trim().split(/\r?\n/).map(JSON.parse);
if (new Set(cases.map(row => row.id)).size !== cases.length) throw new Error("Duplicate brand-tone scenario.");

const guides = [
  { organization: "northwind", group: "editing", version: 1, pack: alpha },
  { organization: "harbour", group: "editing", version: 1, pack: beta },
];

const outcomes = { northwind: {}, harbour: {} };
const result = cases.map((row, index) => {
  const organizations = guides.map(organizationGuide => {
    const { organization, group, version, pack } = organizationGuide;
    const response = checker({
      schemaVersion: 1, editorId: "brand-tone-evaluation", paragraphId: row.id, revision: index + 1,
      locale: "en-US", text: row.text, preferencesVersion: 1, languageMode: "auto",
      preferences: { tone: row.toneEnabled !== false }, organizationGuide,
    });
    const expected = row.tones === null ? null : {
      profile: pack.brand.name,
      outcome: row.tones.some(label => pack.brand.discouraged.includes(label)) ? "discouraged" :
        row.tones.some(label => pack.brand.preferred.includes(label)) ? "aligned" : "uncertain",
      preferred: row.tones.filter(label => pack.brand.preferred.includes(label)),
      discouraged: row.tones.filter(label => pack.brand.discouraged.includes(label)),
    };
    const actual = response.guide?.brandTone ?? null;
    const labels = response.tones?.map(tone => tone.label) ?? [];
    const passed = response.guide?.organization === organization && response.guide?.group === group &&
      response.guide?.version === version && response.revision === index + 1 &&
      JSON.stringify(actual) === JSON.stringify(expected) &&
      JSON.stringify(labels) === JSON.stringify(row.tones ?? []);
    const output = actual?.outcome ?? "suppressed";
    outcomes[organization][output] = (outcomes[organization][output] ?? 0) + 1;
    return { organization, language: response.language, expected, actual, labels, passed };
  });
  return { ...row, organizations, passed: organizations.every(item => item.passed) };
});

const digest = bytes => createHash("sha256").update(bytes).digest("hex");
console.log(JSON.stringify({
  evaluator: "Codex-authored synthetic drafts, pre-labeled for the scoped English cues and each published brand profile",
  fixtures: { drafts: digest(corpus), organizationGuides: digest(fixture), wordWasm: digest(engine) },
  drafts: result.length, passedDrafts: result.filter(row => row.passed).length,
  assessments: result.length * guides.length,
  passedAssessments: result.flatMap(row => row.organizations).filter(row => row.passed).length,
  outcomes, cases: result,
}, null, 2));
if (result.some(row => !row.passed)) process.exitCode = 1;
