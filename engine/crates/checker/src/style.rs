use std::ops::Range;

use crate::{
    Edit,
    text::{Word, horizontal, preserve_case, prose_sentences},
};

struct Rule {
    phrase: &'static str,
    replacement: &'static str,
    category: &'static str,
    id: &'static str,
    reason: &'static str,
}

const CLARITY: &str = "Shorten the sentence while keeping its request, conditions and details.";
const WORD_CHOICE: &str = "Use a more familiar expression in this context.";

const RULES: &[Rule] = &[
    Rule {
        phrase: "in order to",
        replacement: "to",
        category: "clarity",
        id: "clarity.sentence",
        reason: CLARITY,
    },
    Rule {
        phrase: "at this point in time",
        replacement: "now",
        category: "clarity",
        id: "clarity.sentence",
        reason: CLARITY,
    },
    Rule {
        phrase: "in the event that",
        replacement: "if",
        category: "clarity",
        id: "clarity.sentence",
        reason: CLARITY,
    },
    Rule {
        phrase: "until such time as",
        replacement: "until",
        category: "clarity",
        id: "clarity.sentence",
        reason: CLARITY,
    },
    Rule {
        phrase: "in close proximity to",
        replacement: "near",
        category: "clarity",
        id: "clarity.sentence",
        reason: CLARITY,
    },
    Rule {
        phrase: "in spite of the fact that",
        replacement: "although",
        category: "clarity",
        id: "clarity.sentence",
        reason: CLARITY,
    },
    Rule {
        phrase: "utilize the template",
        replacement: "use the template",
        category: "vocabulary",
        id: "vocabulary.familiar-word",
        reason: WORD_CHOICE,
    },
    Rule {
        phrase: "obtain a copy",
        replacement: "get a copy",
        category: "vocabulary",
        id: "vocabulary.familiar-word",
        reason: WORD_CHOICE,
    },
    Rule {
        phrase: "purchase a ticket",
        replacement: "buy a ticket",
        category: "vocabulary",
        id: "vocabulary.familiar-word",
        reason: WORD_CHOICE,
    },
    Rule {
        phrase: "commence the meeting",
        replacement: "start the meeting",
        category: "vocabulary",
        id: "vocabulary.familiar-word",
        reason: WORD_CHOICE,
    },
    Rule {
        phrase: "discuss about the",
        replacement: "discuss the",
        category: "fluency",
        id: "fluency.discuss",
        reason: "Use a direct object after ‘discuss’.",
    },
    Rule {
        phrase: "participate to the",
        replacement: "participate in the",
        category: "fluency",
        id: "fluency.participate",
        reason: "Use ‘participate in’ for taking part in an event.",
    },
    Rule {
        phrase: "made a decision to",
        replacement: "decided to",
        category: "fluency",
        id: "fluency.decision",
        reason: "Use the direct verb to make the sentence read more smoothly.",
    },
    Rule {
        phrase: "returned back to",
        replacement: "returned to",
        category: "fluency",
        id: "fluency.returned",
        reason: "‘Returned’ already expresses going back.",
    },
    Rule {
        phrase: "manpower requirements",
        replacement: "staffing requirements",
        category: "fluency",
        id: "fluency.inclusive",
        reason: "Describe the staffing needed in gender-neutral terms.",
    },
    Rule {
        phrase: "manned by a crew",
        replacement: "staffed by a crew",
        category: "fluency",
        id: "fluency.inclusive",
        reason: "Describe the crew’s work in gender-neutral terms.",
    },
];

pub fn check(text: &str, words: &[Word<'_>], correctness: &[Edit]) -> Vec<Edit> {
    let mut edits = Vec::new();
    for sentence in prose_sentences(text) {
        let first = words.partition_point(|word| word.start < sentence.start);
        let last = words.partition_point(|word| word.end <= sentence.end);
        if first < last {
            check_sentence(text, sentence, &words[first..last], correctness, &mut edits);
        }
    }
    edits
}

fn check_sentence(
    text: &str,
    sentence: Range<usize>,
    words: &[Word<'_>],
    correctness: &[Edit],
    edits: &mut Vec<Edit>,
) {
    let mut clarity = Vec::new();
    let mut local = Vec::new();
    for (index, word) in words.iter().enumerate() {
        for rule in RULES {
            let mut terms = rule.phrase.split_whitespace();
            if terms.next() != Some(word.lower.as_str()) {
                continue;
            }
            let mut last = word;
            let mut matches = true;
            for (relative, term) in terms.enumerate() {
                let Some(next) = words.get(index + relative + 1) else {
                    matches = false;
                    break;
                };
                if next.text != term || !horizontal(&text[last.end..next.start]) {
                    matches = false;
                    break;
                }
                last = next;
            }
            if !matches || !(word.is_lowercase() || word.start == sentence.start) {
                continue;
            }
            let range = word.start..last.end;
            let replacement = preserve_case(&text[range.clone()], rule.replacement);
            let edit = Edit::one(range, rule.id, rule.category, replacement, rule.reason);
            if rule.category == "clarity" {
                clarity.push(edit);
            } else {
                local.push(edit);
            }
        }
    }

    // Keep clarity edits narrow when another fix needs part of the sentence.
    if clarity.is_empty()
        || correctness
            .iter()
            .any(|edit| edit.range.start < sentence.end && sentence.start < edit.range.end)
    {
        edits.extend(clarity);
        edits.extend(local);
        return;
    }

    let apply = |count| {
        let mut result = text[sentence.clone()].to_owned();
        for edit in clarity[..count].iter().rev() {
            result.replace_range(
                edit.range.start - sentence.start..edit.range.end - sentence.start,
                &edit.replacements[0],
            );
        }
        result
    };
    let mut replacements = vec![apply(clarity.len())];
    if clarity.len() > 1 {
        replacements.push(apply(1));
    }
    edits.push(Edit {
        range: sentence,
        rule: "clarity.sentence",
        category: "clarity",
        replacements,
        explanation: CLARITY.into(),
    });
    edits.extend(local);
}
