# Write with TypeOn · ChatGPT evaluation

18 December 2026 · Windows x64 · one authorized account

## First run

The [60 synthetic briefs](../../../../../../../fixtures/blank-writing.jsonl) ran in file order through TypeOn’s ChatGPT provider. The isolated app used the signed-in connection and the normal account and policy checks. External editor monitoring was disabled. The app supplied only the synthetic brief, language and formatting instructions. No results were inserted or sent as messages. Local test output stays outside version control.

All 60 drafts returned valid responses. Median time from provider dispatch to validated preview was 3.82 seconds. The nearest-rank p95 was 14.83 seconds and the slowest took 23.02 seconds. These timings include the service and network. They exclude launching the app and rendering the card.

I reviewed each response against its fixture expectation, checking relevance, format, preservation of facts, language and the amount of editing required. I counted minor changes such as removing Markdown styling as usable. I counted missing requested content, unnecessary personal information requests and prompts requiring substantial cuts as misses. This is a single model-assisted review. Independent human and native-language review remain open.

| Context | Usable with minor edits | Observations |
| --- | ---: | --- |
| General | 10/10 | The budget and invitation left unknown facts open. The packing list was long. |
| AI prompt | 5/10 | Several prompts expanded into multi-section specifications with many unfilled fields. |
| Document | 10/10 | The two timed agendas fit their durations. Some headings required plain-text cleanup. |
| Email | 9/10 | One response requested extra identifying details. |
| Message | 10/10 | Short requests preserved constraints, quantities and mixed-language phrases. |
| Title | 10/10 | Single-line titles passed the requested word and character limits. |
| **Total** | **54/60** | **90% by this rubric on this run.** |

The six misses were rows 11, 12, 14, 17, 18 and 35. Row 11 described a commute without an explicit reading screen. Row 12 requested prioritization and usability scenarios without a testable outcome. The checkout critique and budget itinerary in rows 14 and 17 exceeded 3,000 characters and required substantial simplification. Row 18 prohibited synthetic data as well as real data, contrary to the fixture expectation. Row 35 asked for a name, email address and order date instead of preserving the missing order number as a placeholder. I found no invented critical figures or unrequested actions. Quoted instructions remained text.

## Suggestions and revision

The first two starter responses contained three plain-text templates each. Both fell back to local starters because the parser rejected square brackets. The original two-sentence revision retained a long list. These three checks are separate from the 60-brief score.

The revised parser accepts short, balanced placeholders in editable text. It rejects links, markup, malformed fields and non-plain labels. The first placeholder is selected for editing. The prompt defaults now favor concise, directly usable drafts and give explicit revision length and format priority. Both saved starter responses parsed locally after the change.

## Five authorized follow-up requests

| Case | Observed result | Provider time |
| --- | --- | ---: |
| 11 · reading app | The prompt specified the reading screen, interruptions and an observable resume-reading test. It shrank from 2,260 to 543 characters. | 4.83 s |
| 35 · delivery estimate | The email used an order number placeholder without asking for additional personal data. | 3.71 s |
| AI prompt starters | Three accepted starters covered design, features and acceptance tests. | 5.49 s |
| Email starters | Three accepted starters covered a follow-up, information request and thank-you. | 4.93 s |
| Revise the new row 11 draft | Exactly two sentences preserved the reading screen and usability test. | 3.90 s |

The follow-up used a newly generated, shorter source for the revision. The original long source was not retested. The five follow-ups do not change the first-run score. The revised templates still need a full independent evaluation. The separate TypeOn service account path has no live score from this exercise.

## Local verification of the revised requests

The packaged engine passed all 480 request checks across the 60 synthetic briefs, six categories and nine locales. Each brief ran with the default direction and three optional directions in both multiline and single-line modes. The checks covered exact brief and locale preservation, formatting instructions, available character budget, and exclusion of prior draft text and evaluation criteria. Local evidence is in `evidence/build/qa-write-next/verify-local-revised.log`.

No provider was contacted and no additional quota was used. The user chose local verification only. This check produced no new drafts or quality score.
