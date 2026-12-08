const protectedText = /https?:\/\/[^\s<>"“”]+|www\.[^\s<>"“”]+|[\w.+-]+@[\w.-]+\.[a-z]+|"[^"\r\n]*(?:"|$)|“[^”\r\n]*(?:”|$)|‘(?:[^’\r\n]|’(?=[\p{L}\p{N}]))*(?:’(?![\p{L}\p{N}])|$)|(?<![\p{L}\p{N}])'(?:[^'\r\n]|'(?=[\p{L}\p{N}]))*(?:'(?![\p{L}\p{N}])|$)/giu;

const negations = [
  ["cannot", "can't"], ["will not", "won't"],
  ["do not", "don't"], ["does not", "doesn't"], ["did not", "didn't"],
  ["have not", "haven't"], ["has not", "hasn't"], ["had not", "hadn't"],
  ["is not", "isn't"], ["are not", "aren't"], ["was not", "wasn't"], ["were not", "weren't"],
  ["could not", "couldn't"], ["would not", "wouldn't"], ["should not", "shouldn't"],
];

const subjectForms = [
  ["I am", "I'm"], ["I will", "I'll"],
  ["we are", "we're"], ["we will", "we'll"],
  ["you are", "you're"], ["you will", "you'll"],
  ["they are", "they're"], ["they will", "they'll"],
  ["he will", "he'll"], ["she will", "she'll"], ["it will", "it'll"],
];

// Contract "have" only as an auxiliary. Leave possession and "have to" alone.
const participles = "been|had|seen|done|made|said|sent|taken|gone|found|kept|read|written|heard|checked|verified|recorded|reserved|reviewed|attached|received|approved|completed|reported|confirmed|submitted|changed";
const perfectForms = [["I have", "I've"], ["we have", "we've"], ["you have", "you've"], ["they have", "they've"]];

const formalEdits = [
  [/, but\b/gi, ", yet"],
  [/\bonly if\b/gi, "only on condition that"],
  [/\bonly after(?= (?:I|we|you|they|he|she|it) (?:have|has|had)\b)/gi, "only once"],
  [/\bwaiting for (?=(?:confirmation|approval|permission|a response|a reply|feedback)\b)/gi, "awaiting "],
  [/\bstill checking\b/gi, "continuing to check"],
  [/\bI cannot confirm\b/g, "I am unable to confirm"],
  [/\buntil we hear from\b/gi, "until we receive word from"],
  [/\b(the|this|that) (count|total) does not include\b/gi, (_, article, noun) => article + " " + noun + " excludes"],
  [/\b(the|this|that) (count|total) excludes\b/gi, (_, article, noun) => article + " " + noun + " does not include"],
  [/\b(report|briefing|appendix|document|summary|letter|memo|guide|book|table|checklist) will include\b/gi, (_, subject) => subject + " will contain"],
  // Move the same addressee after a simple direct object. Leave complex or named objects alone.
  [/\bsend (\p{Lu}[\p{L}\p{M}'’-]*) ((?:the|a|an|my|our|your) [a-z](?:[a-z0-9 -]{0,78}?[a-z0-9])?)(?= (?:on|before|by|after) (?:Monday|Tuesday|Wednesday|Thursday|Friday|Saturday|Sunday|\d|noon\b|midnight\b)|[.!?]|$)/gu,
    (_, recipient, object) => "send " + object + " to " + recipient],
];

const plainEdits = [
  [/, yet\b/gi, ", but"],
  [/\bonly on condition that\b/gi, "only if"],
  [/\bawaiting (?=(?:confirmation|approval|permission|a response|a reply|feedback)\b)/gi, "waiting for "],
  [/\bcontinuing to check\b/gi, "still checking"],
  [/\bhold the reservation\b/gi, "keep the reservation"],
  [/\b(the|this) (count|total) excludes\b/gi, (_, article, noun) => article + " " + noun + " leaves out"],
];

// All candidates come from edits to the user's source. Groq only selects an ID.
export function voiceCandidates(source, instruction) {
  source = source.trim();
  const useContractions = instruction.endsWith("Use natural contractions where they fit.");
  const avoidContractions = instruction.endsWith("Avoid contractions.");
  const base = outsideProtectedText(source, text => {
    if (useContractions) {
      text = replaceForms(text, negations);
      text = replaceForms(text, subjectForms);
      return replaceForms(text, perfectForms, "(?= (?:" + participles + ")\\b)");
    }
    if (avoidContractions) {
      const expanded = [...negations, ...subjectForms, ...perfectForms].map(([long, short]) => [short, long]);
      return replaceForms(text, expanded);
    }
    return text;
  });

  const rules = instruction.includes("conversational voice") ? plainEdits :
    instruction.includes("formal voice") ? formalEdits : [];
  return [...new Set([base, ...rules.map(([pattern, wording]) =>
    outsideProtectedText(base, text => text.replace(pattern, (...match) =>
      typeof wording === "string" ? preserveCapital(match[0], wording) : wording(...match))))])]
    .filter(candidate => candidate !== source && candidate.length <= 4096);
}

export function selectVoiceCandidate(reply, candidates) {
  try {
    const answer = JSON.parse(reply);
    if (answer && Object.keys(answer).length === 1) {
      const index = candidates.findIndex((_, index) => String(index + 1) === answer.choice);
      return index < 0 ? null : { text: candidates[index], choice: index + 1 };
    }
  } catch {
    // An invalid reply cannot add an option.
  }
  return null;
}

function replaceForms(text, forms, suffix = "") {
  for (const [before, after] of forms) {
    const pattern = new RegExp("(?<![\\p{L}\\p{M}\\p{N}])" + before.replace("'", "['’]") +
      "(?![\\p{L}\\p{M}\\p{N}])" + suffix, "giu");
    text = text.replace(pattern, match => preserveCapital(match, after));
  }
  return text;
}

function preserveCapital(before, after) {
  return /^\p{Lu}/u.test(before) ? after[0].toUpperCase() + after.slice(1) : after;
}

function outsideProtectedText(source, edit) {
  let cursor = 0;
  let result = "";
  for (const match of source.matchAll(protectedText)) {
    result += edit(source.slice(cursor, match.index)) + match[0];
    cursor = match.index + match[0].length;
  }
  return result + edit(source.slice(cursor));
}
