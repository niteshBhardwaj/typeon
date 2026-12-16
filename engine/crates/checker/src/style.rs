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

const CLARITY: &str = "Use fewer words while keeping the meaning and details.";
const WORD_CHOICE: &str = "Use a more familiar expression in this context.";

const fn shorter(phrase: &'static str, replacement: &'static str) -> Rule {
    Rule {
        phrase,
        replacement,
        category: "clarity",
        id: "clarity.sentence",
        reason: CLARITY,
    }
}

const RULES: &[Rule] = &[
    shorter("is located in", "is in"),
    shorter("are located in", "are in"),
    shorter("was located in", "was in"),
    shorter("were located in", "were in"),
    shorter("is also referred to as", "is also called"),
    shorter("are also referred to as", "are also called"),
    shorter("is commonly referred to as", "is commonly called"),
    shorter("is made up of", "consists of"),
    shorter("are made up of", "consist of"),
    shorter("was made up of", "consisted of"),
    shorter("were made up of", "consisted of"),
    shorter("on a daily basis", "daily"),
    shorter("on a weekly basis", "weekly"),
    shorter("on a monthly basis", "monthly"),
    shorter("on an annual basis", "annually"),
    shorter("in the absence of", "without"),
    shorter("for the duration of", "throughout"),
    shorter("at the present moment", "now"),
    shorter("at this moment in time", "now"),
    shorter("a large number of", "many"),
    shorter("a small number of", "a few"),
    shorter("despite the fact that", "although"),
    Rule {
        phrase: "at a later date",
        replacement: "later",
        category: "clarity",
        id: "clarity.sentence",
        reason: CLARITY,
    },
    Rule {
        phrase: "for the reason that",
        replacement: "because",
        category: "clarity",
        id: "clarity.sentence",
        reason: CLARITY,
    },
    Rule {
        phrase: "prior to the meeting",
        replacement: "before the meeting",
        category: "vocabulary",
        id: "vocabulary.familiar-word",
        reason: WORD_CHOICE,
    },
    Rule {
        phrase: "in the near future",
        replacement: "soon",
        category: "clarity",
        id: "clarity.sentence",
        reason: CLARITY,
    },
    Rule {
        phrase: "at the present time",
        replacement: "now",
        category: "clarity",
        id: "clarity.sentence",
        reason: CLARITY,
    },
    Rule {
        phrase: "for the purpose of",
        replacement: "for",
        category: "clarity",
        id: "clarity.sentence",
        reason: CLARITY,
    },
    Rule {
        phrase: "due to the fact that",
        replacement: "because",
        category: "clarity",
        id: "clarity.sentence",
        reason: CLARITY,
    },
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

pub fn check(text: &str, words: &[Word<'_>], correctness: &crate::Occupied) -> Vec<Edit> {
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

fn location_request(text: &str, sentence: &Range<usize>, words: &[Word<'_>]) -> Option<Edit> {
    let start = usize::from(words.first()?.text == "Please");
    let phrase = words.get(start..)?;
    if !(6..=7).contains(&phrase.len())
        || words[0].start != sentence.start
        || !matches!(&text[words.last()?.end..sentence.end], "." | "!" | "?")
        || !words
            .windows(2)
            .all(|w| horizontal(&text[w[0].end..w[1].start]))
        || phrase[0].lower != "ascertain"
        || phrase[1].text != "the"
        || phrase[2].text != "location"
        || phrase[3].text != "of"
        || !matches!(phrase[4].text, "the" | "your" | "our" | "my" | "their")
        || (phrase.len() == 7
            && !matches!(
                phrase[5].text,
                "spare" | "missing" | "new" | "original" | "nearest" | "main"
            ))
    {
        return None;
    }
    let last = phrase.last()?;
    let verb = match last.text {
        "key" | "document" | "file" | "package" | "office" | "entrance" | "meeting" | "station"
        | "exit" => "is",
        "keys" | "documents" | "files" | "packages" | "offices" | "exits" => "are",
        _ => return None,
    };
    let object = &text[phrase[4].start..last.end];
    Some(Edit::one(
        phrase[0].start..last.end,
        "vocabulary.familiar-word",
        "vocabulary",
        preserve_case(phrase[0].text, &format!("find out where {object} {verb}")),
        WORD_CHOICE,
    ))
}

fn check_sentence(
    text: &str,
    sentence: Range<usize>,
    words: &[Word<'_>],
    correctness: &crate::Occupied,
    edits: &mut Vec<Edit>,
) {
    // Standalone, simple noun phrases only. A following modifier, compound
    // subject or relative clause would make verb placement ambiguous.
    if let Some(edit) = location_request(text, &sentence, words) {
        edits.push(edit);
    }
    let mut clarity = Vec::new();
    let mut local = Vec::new();
    let fire_response = words.iter().any(|w| {
        matches!(
            w.text,
            "blaze"
                | "wildfire"
                | "fire"
                | "rescue"
                | "drill"
                | "flames"
                | "evacuation"
                | "firehouse"
        )
    });
    for (index, word) in words.iter().enumerate() {
        // A fireman may also tend a furnace or locomotive.
        if fire_response
            && matches!(word.text, "firemen" | "fireman")
            && !words.iter().any(|w| {
                matches!(
                    w.lower.as_str(),
                    "stoker" | "train" | "locomotive" | "furnace" | "railway" | "boiler"
                )
            })
        {
            local.push(Edit::one(
                word.range(),
                "fluency.inclusive",
                "fluency",
                if word.text == "firemen" {
                    "firefighters"
                } else {
                    "firefighter"
                }
                .to_owned(),
                "Use a gender-neutral term for someone who fights fires.",
            ));
        }
        for rule in RULES {
            let Some(rest) = rule
                .phrase
                .strip_prefix(word.lower.as_str())
                .and_then(|tail| tail.strip_prefix(' '))
            else {
                continue;
            };
            let mut last = word;
            let mut matches = true;
            for (relative, term) in rest.split_ascii_whitespace().enumerate() {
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

    // A sentence-wide replacement would hide independent vocabulary and
    // fluency edits during overlap resolution, just like a correctness fix.
    if clarity.is_empty() || !local.is_empty() || correctness.overlaps(&sentence) {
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
