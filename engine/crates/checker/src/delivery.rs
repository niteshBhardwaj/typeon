use std::ops::Range;

use serde::Serialize;

use crate::{
    Edit, language,
    text::{prose_sentences, words},
};

const MIN_TONE_CHARS: usize = 150;
const MAX_FEEDBACK_CHARS: usize = 2_000;
const LABEL_THRESHOLD: u8 = 5;

#[derive(Serialize)]
pub struct ToneFinding {
    pub label: &'static str,
    pub explanation: &'static str,
}

#[derive(Serialize)]
pub struct ImpactNote {
    pub title: &'static str,
    pub explanation: &'static str,
}

#[derive(Default)]
pub struct Feedback {
    pub tones: Vec<ToneFinding>,
    pub edits: Vec<Edit>,
    pub impact: Option<ImpactNote>,
}

struct Sentence<'a> {
    range: Range<usize>,
    text: &'a str,
    lower: String,
}

struct RequestCue {
    verb_offset: usize,
    imperative: bool,
    deadline: bool,
}

pub enum ReviewScope {
    Selection,
    Document { punctuation: bool },
}

pub fn check(text: &str, tone_enabled: bool, impact_enabled: bool, scope: ReviewScope) -> Feedback {
    let mut feedback = Feedback::default();
    if !tone_enabled && !impact_enabled {
        return feedback;
    }
    let chars = text.trim().chars().take(MAX_FEEDBACK_CHARS + 1).count();
    if chars > MAX_FEEDBACK_CHARS {
        return feedback;
    }

    let sentences: Vec<_> = prose_sentences(text)
        .into_iter()
        .map(|range| Sentence {
            text: &text[range.clone()],
            lower: text[range.clone()].to_ascii_lowercase(),
            range,
        })
        .collect();
    let requests: Vec<_> = sentences
        .iter()
        .enumerate()
        .filter_map(|(index, sentence)| {
            request(sentence.text, &sentence.lower).map(|cue| (index, cue))
        })
        .collect();

    if tone_enabled {
        let mut direct = 0;
        let mut urgent = 0;
        for (index, cue) in &requests {
            let sentence = &sentences[*index];
            let pressure = sentences.get(index + 1).is_some_and(|next| {
                text[sentence.range.end..next.range.start]
                    .chars()
                    .all(char::is_whitespace)
                    && matches!(
                        next.lower.as_str(),
                        "do not miss this deadline."
                            | "no more excuses."
                            | "this cannot wait."
                            | "this is not optional."
                            | "don’t make me ask again."
                            | "don't make me ask again."
                    )
            });
            let statement = sentence.text.trim_end_matches('!');
            let emphatic = statement.len() < sentence.text.len();
            direct = direct.max(u8::from(cue.imperative) * 3 + u8::from(cue.deadline) * 2);
            urgent = urgent.max(u8::from(cue.deadline) * 2 + u8::from(pressure || emphatic) * 3);

            // Leave ordinary imperatives alone. A checked rewrite changes only the request's lead-in.
            if cue.imperative
                && cue.deadline
                && (pressure || emphatic)
                && !statement.ends_with(['?', ',', ';', ':', ' '])
            {
                let (prefix, command) = sentence.text.split_at(cue.verb_offset);
                let polite = if prefix.is_empty() {
                    "Please"
                } else {
                    "please"
                };
                let (verb, body) = command.split_once(' ').expect("checked command");
                let tail = body.trim_end_matches('!');
                let period = if emphatic && !tail.ends_with('.') {
                    "."
                } else {
                    ""
                };
                let replacement = format!(
                    "{prefix}{polite} {} {tail}{period}",
                    verb.to_ascii_lowercase()
                );
                feedback.edits.push(Edit::one(
                    sentence.range.clone(),
                    "delivery.diplomatic-request",
                    "delivery",
                    replacement,
                    "Soften the wording while keeping the addressee, request and deadline.",
                ));
            }
        }

        // A repeated mark can be intentional. Offer a quieter version only
        // as tone feedback and never alongside a full rewrite of that request.
        if matches!(scope, ReviewScope::Document { punctuation: true }) {
            for sentence in &sentences {
                let Some(mark @ ('!' | '?')) = sentence.text.chars().next_back() else {
                    continue;
                };
                let stem = sentence.text.trim_end_matches(mark);
                let run = sentence.text.len() - stem.len();
                if run < 2
                    || !stem.ends_with(char::is_alphabetic)
                    || !stem.contains(' ')
                    || stem.contains(['!', '?', '=', '_', '{', '}'])
                    || feedback
                        .edits
                        .iter()
                        .any(|edit| edit.range == sentence.range)
                {
                    continue;
                }
                feedback.edits.push(Edit::one(
                    sentence.range.end - run..sentence.range.end,
                    "delivery.repeated-emphasis",
                    "delivery",
                    mark.to_string(),
                    "A single punctuation mark can make this sound calmer.",
                ));
            }
        }

        // An explicit selection can be a single sentence. Keep the same evidence threshold.
        if chars >= MIN_TONE_CHARS || matches!(scope, ReviewScope::Selection) {
            let thanks = sentences
                .iter()
                .any(|sentence| sentence.lower.starts_with("thank you for "));
            let appreciation = sentences.iter().any(|sentence| {
                sentence.lower.starts_with("i appreciate ")
                    || sentence.lower.starts_with("we appreciate ")
            });
            let appreciative = u8::from(thanks) * 3 + u8::from(appreciation) * 3;
            for (score, label, explanation) in [
                (
                    direct,
                    "Direct",
                    "The request uses a clear command and names a deadline.",
                ),
                (
                    urgent,
                    "Urgent",
                    "The deadline is emphasized by a forceful follow-up or punctuation.",
                ),
                (
                    appreciative,
                    "Appreciative",
                    "The wording explicitly thanks the reader and expresses appreciation.",
                ),
            ] {
                if score >= LABEL_THRESHOLD {
                    feedback.tones.push(ToneFinding { label, explanation });
                }
            }
        }
    }
    if impact_enabled
        && let [(index, cue)] = requests.as_slice()
        && *index >= 2
        && cue.deadline
        && text[sentences[0].range.start..sentences[*index].range.start]
            .chars()
            .count()
            >= 100
        && sentences[..*index].iter().all(is_background)
        && sentences[..*index].windows(2).all(|pair| {
            text[pair[0].range.end..pair[1].range.start]
                .chars()
                .all(char::is_whitespace)
        })
        && text[sentences[index - 1].range.end..sentences[*index].range.start]
            .chars()
            .all(char::is_whitespace)
    {
        feedback.impact = Some(ImpactNote {
            title: "Lead with the request",
            explanation: "The action and deadline come after the background. Could you put both in the opening sentence?",
        });
    }
    feedback
}

pub fn check_selection(text: &str, english: bool) -> Feedback {
    if text.trim().chars().take(MAX_FEEDBACK_CHARS + 1).count() > MAX_FEEDBACK_CHARS {
        return Feedback::default();
    }
    // Keep the narrow rewrite rules and use additional cues only for the selection's tone label.
    let mut feedback = check(text, true, false, ReviewScope::Selection);
    let mut diplomatic = false;
    let mut polite_request = false;
    let mut conversational = false;
    let mut firm_status = false;
    let (mut direct, mut urgent, mut appreciative, mut friendly, mut professional, mut neutral) =
        (false, false, false, false, false, false);
    for (_, line) in language::prose_lines(text) {
        for (range, finished) in language::sentences(line) {
            let utterance = line[range.clone()].trim();
            if !utterance.starts_with(char::is_alphabetic)
                || utterance.contains(['`', '<', '>', '{', '}', '='])
            {
                continue;
            }
            let lower = utterance.to_ascii_lowercase();
            let tokens = words(&lower);
            let cue = |lead: &[&str]| {
                lead.iter().any(|phrase| {
                    lower.strip_prefix(phrase).is_some_and(|tail| {
                        tail.is_empty()
                            || tail.starts_with(|ch: char| !ch.is_alphanumeric() && ch != '\'')
                    })
                })
            };
            appreciative |= cue(&[
                "thanks",
                "thank you",
                "many thanks",
                "i appreciate",
                "i really appreciate",
                "we really appreciate",
                "much appreciated",
                "we appreciate",
                "i'm grateful",
                "i’m grateful",
                "great work",
                "well done",
            ]);
            let courteous = cue(&["please", "could you", "would you", "can you"]);
            let formal = cue(&[
                "kind regards",
                "best regards",
                "sincerely",
                "i am writing to",
                "i am writing regarding",
                "we are writing to",
                "we are writing regarding",
                "we are pleased to confirm",
                "we regret to inform",
                "i regret to inform",
                "i look forward to hearing from you",
                "we look forward to hearing from you",
                "we are pleased to inform",
                "i would like to request",
                "we would like to request",
                "for your consideration",
                "please be advised",
                "please find attached",
            ]) || tokens.len() >= 2 && cue(&["dear"]);
            professional |= formal
                || cue(&[
                    "we are awaiting",
                    "we're awaiting",
                    "we’re awaiting",
                    "we are still awaiting",
                    "we're still awaiting",
                    "we’re still awaiting",
                    "i am awaiting",
                    "i am following up",
                    "we are following up",
                    "in accordance with",
                    "as requested",
                    "per our discussion",
                ]);
            // Courtesy by itself is common to every register. Look at how the
            // request is framed and at the surrounding sentences as well.
            // Past possibilities ("could we have missed ...?") aren't requests.
            // Keep noun phrases like "could we have a minute?" eligible.
            let retrospective = cue(&["could we have", "could you have", "would you have"])
                && tokens.get(3).is_some_and(|word| {
                    let verb = word.lower.as_str();
                    (verb.len() > 3 && verb.ends_with("ed"))
                        || (verb.len() > 4 && verb.ends_with("en"))
                        || matches!(
                            verb,
                            "left"
                                | "seen"
                                | "lost"
                                | "sent"
                                | "gone"
                                | "done"
                                | "read"
                                | "met"
                                | "said"
                                | "found"
                                | "heard"
                        )
                });
            let collaborative = !retrospective
                && cue(&[
                    "could we",
                    "would you be able to",
                    "would it be possible",
                    "would you mind",
                    "may i suggest",
                    "perhaps we could",
                    "it would help if",
                    "it would be helpful",
                    "i would appreciate it if",
                    "we would appreciate it if",
                ]);
            diplomatic |= collaborative && tokens.len() >= 4;
            polite_request |= courteous && tokens.len() >= 3 && !formal && !retrospective;
            conversational |= lower.split_whitespace().any(|word| {
                matches!(
                    word,
                    "we're" | "we’re" | "i'm" | "i’m" | "let's" | "let’s" | "you'll" | "you’ll"
                )
            });
            firm_status |= !cue(&["no", "nothing", "neither"])
                && [
                    " is still outstanding",
                    " remains outstanding",
                    " is overdue",
                    " is required",
                    " is due today",
                ]
                .iter()
                .any(|phrase| lower.contains(phrase));
            friendly |= !collaborative
                && !retrospective
                && cue(&["could you", "can you", "would you"])
                && utterance.ends_with('?')
                && tokens.len() >= 4
                || cue(&[
                    "hi",
                    "hey",
                    "hello",
                    "i hope you're doing well",
                    "i hope you’re doing well",
                    "have a great day",
                    "hope you are well",
                    "hope you’re doing well",
                    "hope you're doing well",
                    "happy to help",
                    "great to hear from you",
                ]);

            let command = request(utterance, &lower).is_some_and(|request| request.imperative)
                || tokens.len() >= 3
                    && cue(&["stop sending", "call me", "tell me", "reply to"])
                    && !utterance.ends_with('?')
                || english
                    && tokens.len() >= 3
                    && cue(&[
                        "finish",
                        "fix",
                        "add",
                        "remove",
                        "check",
                        "update",
                        "let me know",
                        "make sure",
                        "deliver",
                        "review",
                        "complete",
                        "confirm",
                    ]);
            direct |= command;
            if ![
                "not urgent",
                "isn't urgent",
                "isn’t urgent",
                "no rush",
                "no need to rush",
            ]
            .iter()
            .any(|phrase| lower.contains(phrase))
            {
                urgent |= cue(&[
                    "urgent",
                    "this cannot wait",
                    "this can't wait",
                    "this can’t wait",
                    "we need this today",
                    "we need this immediately",
                    "this is urgent",
                    "this is time sensitive",
                ]) || (courteous || command)
                    && (tokens
                        .iter()
                        .any(|word| matches!(word.lower.as_str(), "asap" | "immediately"))
                        || lower.contains("right away"));
            }
            let has_statement = tokens.iter().any(|word| {
                matches!(
                    word.lower.as_str(),
                    "am" | "is"
                        | "are"
                        | "was"
                        | "were"
                        | "will"
                        | "has"
                        | "have"
                        | "can"
                        | "should"
                        | "would"
                        | "could"
                )
            });
            let english_prose =
                english || cue(&["the", "there is", "there are", "this is", "those are"]);
            neutral |= english_prose
                && tokens.len() >= 4
                && (finished || tokens.len() >= 6 && has_statement);
        }
    }

    friendly |= conversational && polite_request && !professional && !diplomatic && !urgent;
    direct |= firm_status && polite_request && !diplomatic;
    for (detected, label, explanation) in [
        (direct, "Direct", "The wording gives a clear instruction."),
        (urgent, "Urgent", "The wording asks for prompt action."),
        (
            appreciative,
            "Appreciative",
            "The wording expresses thanks or appreciation.",
        ),
        (
            friendly,
            "Friendly",
            "The wording uses a greeting, conversational phrasing or a personal request.",
        ),
        (
            professional,
            "Professional",
            "The wording uses formal correspondence or business language.",
        ),
        (
            diplomatic,
            "Diplomatic",
            "The request uses indirect or collaborative phrasing.",
        ),
    ] {
        if detected && !feedback.tones.iter().any(|finding| finding.label == label) {
            feedback.tones.push(ToneFinding { label, explanation });
        }
    }
    if feedback.tones.is_empty() && neutral {
        feedback.tones.push(ToneFinding {
            label: "Neutral",
            explanation: "The wording is straightforward, with no strong emotional cue.",
        });
    }
    feedback
}

fn is_background(sentence: &Sentence<'_>) -> bool {
    sentence.text.ends_with('.')
        && ![
            "please ",
            "could you ",
            "can you ",
            "would you ",
            "let me know",
            "need you to ",
            "i need ",
            "we need ",
            " must ",
            "want you to ",
        ]
        .iter()
        .any(|marker| sentence.lower.contains(marker))
}

fn request(text: &str, lower: &str) -> Option<RequestCue> {
    let mut verb_offset = 0;
    if let Some((address, body)) = text.split_once(", ")
        && (1..=3).contains(&address.split_whitespace().count())
        && address.split_whitespace().all(|name| {
            name.starts_with(char::is_uppercase)
                && name.chars().all(|ch| ch.is_alphabetic() || ch == '-')
        })
    {
        verb_offset = text.len() - body.len();
    }
    let body = &lower[verb_offset..];
    let preamble = [
        "please ",
        "could you ",
        "would you ",
        "can you ",
        "i need you to ",
        "we need you to ",
    ]
    .into_iter()
    .find(|prefix| body.starts_with(prefix))
    .unwrap_or("");
    let command = &body[preamble.len()..];
    let (verb, object) = command.split_once(' ')?;
    if !matches!(
        verb,
        "send"
            | "share"
            | "confirm"
            | "submit"
            | "review"
            | "return"
            | "upload"
            | "reply"
            | "approve"
            | "sign"
    ) || ![
        "the ", "your ", "my ", "our ", "me ", "a ", "an ", "this ", "whether ", "it ", "to ",
    ]
    .iter()
    .any(|prefix| object.starts_with(prefix))
    {
        return None;
    }
    Some(RequestCue {
        verb_offset,
        imperative: preamble.is_empty() && !text.ends_with('?'),
        deadline: deadline(object),
    })
}

fn deadline(text: &str) -> bool {
    let words: Vec<_> = text
        .split_whitespace()
        .map(|word| word.trim_matches(|ch: char| matches!(ch, ',' | '.' | '!' | '?' | ')' | '(')))
        .collect();
    words.windows(2).enumerate().any(|(index, pair)| {
        if !matches!(pair[0], "by" | "before") {
            return false;
        }
        let bound = if matches!(pair[1], "next" | "this") {
            words.get(index + 2).copied().unwrap_or("")
        } else {
            pair[1]
        };
        matches!(
            bound,
            "today"
                | "tomorrow"
                | "monday"
                | "tuesday"
                | "wednesday"
                | "thursday"
                | "friday"
                | "saturday"
                | "sunday"
                | "noon"
                | "midnight"
                | "eod"
                | "cob"
        ) || (bound
            .bytes()
            .next()
            .is_some_and(|byte| byte.is_ascii_digit())
            && (bound.contains(':')
                || bound.matches('-').count() == 2
                || words
                    .get(index + 2)
                    .is_some_and(|word| matches!(*word, "am" | "pm" | "a.m" | "p.m"))))
    })
}
