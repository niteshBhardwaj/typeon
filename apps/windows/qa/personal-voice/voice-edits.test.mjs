import assert from "node:assert/strict";
import { test } from "node:test";
import { selectVoiceCandidate, voiceCandidates } from "./voice-edits.mjs";

const conversational = "Match the writer's conversational voice for a message. Prefer short sentences. Use natural contractions where they fit.";
const formal = "Match the writer's formal voice for a document. Vary sentence length and use longer sentences where they help. Avoid contractions.";

test("preserves the two actors and bounds who has checked what", () => {
  const draft = "We have checked the headings, but Jordan has not checked the totals.";
  assert.deepEqual(voiceCandidates(draft, conversational), [
    "We've checked the headings, but Jordan hasn't checked the totals.",
  ]);
  assert.deepEqual(voiceCandidates(draft, formal), [
    "We have checked the headings, yet Jordan has not checked the totals.",
  ]);
});

test("offers a document edit even when there is nothing to expand", () => {
  const draft = "We have reserved 11 places. The total excludes the places held for staff.";
  assert.deepEqual(voiceCandidates(draft, formal), [
    "We have reserved 11 places. The total does not include the places held for staff.",
  ]);
});

test("preserves addressee roles and verbatim deadline boundaries", () => {
  assert.deepEqual(voiceCandidates("I will send Maya the draft before noon on Thursday.", formal), [
    "I will send the draft to Maya before noon on Thursday.",
  ]);
  assert.deepEqual(voiceCandidates("I will send Maya the draft by noon on Thursday.", conversational), [
    "I'll send Maya the draft by noon on Thursday.",
  ]);
});

test("leaves quoted language, URLs, names and possession intact", () => {
  const draft = 'I have a copy. We will keep "We will not approve it" at https://example.org/but.';
  assert.deepEqual(voiceCandidates(draft, conversational), [
    'I have a copy. We\'ll keep "We will not approve it" at https://example.org/but.',
  ]);
  assert.deepEqual(voiceCandidates("We have a copy. Alice owns it.", formal), []);
  assert.deepEqual(voiceCandidates("We’ll retain ‘We can’t review it’ for the record.", formal), [
    "We will retain ‘We can’t review it’ for the record.",
  ]);
});

test("accepts only the selected local option, never a model-authored string", () => {
  const choices = ["We have reserved 11 places.", "We still have 11 places reserved."];
  assert.deepEqual(selectVoiceCandidate('{"choice":"2"}', choices), { text: choices[1], choice: 2 });
  for (const reply of [
    '{"choice":"0"}', '{"choice":"3"}', '{"choice":1}', '{"choice":"1","text":"12 places"}',
    '{"text":"We have reserved 12 places."}', "We have reserved 12 places.", "null",
  ]) {
    assert.equal(selectVoiceCandidate(reply, choices), null);
  }
});
