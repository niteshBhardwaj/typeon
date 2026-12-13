use crate::{
    Edit,
    dialect::Dialect,
    text::{Word, capitalize, horizontal},
};

pub fn check(text: &str, words: &[Word<'_>], dialect: Dialect, edits: &mut Vec<Edit>) {
    for (index, word) in words.iter().enumerate() {
        let next = words.get(index + 1);
        if word.text.starts_with('i')
            && (first_person_contraction(&word.lower)
                || word.lower == "i"
                    && !index.checked_sub(1).is_some_and(|n| {
                        matches!(
                            words[n].lower.as_str(),
                            "variable"
                                | "index"
                                | "item"
                                | "option"
                                | "chapter"
                                | "figure"
                                | "section"
                                | "part"
                                | "letter"
                                | "column"
                                | "row"
                                | "appendix"
                                | "parameter"
                        ) && horizontal(&text[words[n].end..word.start])
                    })
                    && !text[..word.start].ends_with(['(', '[', '\'', '"', '“'])
                    && next.is_some_and(|next| {
                        (pronoun_context(&next.lower)
                            || crate::context::negative_contraction("i", next.text).is_some())
                            && horizontal(&text[word.end..next.start])
                    }))
        {
            edits.push(single(
                word.range(),
                "punctuation.capitalize-pronoun",
                capitalize(word.text),
                "Capitalize the first-person pronoun.",
            ));
        }

        if let Some(next) = next {
            let gap = &text[word.end..next.start];
            let starts_clause = index == 0
                || text[words[index - 1].end..word.start].contains(['.', '?', '!', '\n']);
            let response = starts_clause
                && matches!(word.text, "Yes" | "No")
                && horizontal(gap)
                && matches!(
                    next.text,
                    "please" | "wait" | "I" | "we" | "you" | "they" | "he" | "she"
                );
            // A short opening time clause followed by an inverted question.
            // Require contiguous words to avoid crossing code and quoted passages.
            if index >= 2
                && starts_time_clause(text, words, index)
                && horizontal(gap)
                && matches!(
                    next.lower.as_str(),
                    "can" | "could" | "will" | "would" | "should"
                )
                && words.get(index + 2).is_some_and(|subject| {
                    matches!(
                        subject.lower.as_str(),
                        "you" | "we" | "they" | "i" | "he" | "she"
                    ) && horizontal(&text[next.end..subject.start])
                })
            {
                edits.push(single(
                    word.range(),
                    "punctuation.comma",
                    format!("{},", word.text),
                    "A comma separates the opening time clause from the question.",
                ));
            }
            let speech = matches!(
                word.lower.as_str(),
                "asked" | "said" | "replied" | "whispered" | "shouted" | "answered"
            ) && speech_start(text, next, gap);
            let quotation = speech && !gap.starts_with(',');
            if speech
                && next.is_lowercase()
                && matches!(
                    next.text,
                    "where"
                        | "what"
                        | "when"
                        | "who"
                        | "why"
                        | "how"
                        | "can"
                        | "could"
                        | "will"
                        | "would"
                        | "did"
                        | "do"
                        | "does"
                        | "are"
                        | "is"
                        | "please"
                        | "we"
                        | "you"
                        | "it"
                        | "hello"
                        | "thanks"
                        | "yes"
                        | "no"
                )
            {
                edits.push(single(
                    next.range(),
                    "punctuation.capitalize-speech",
                    capitalize(next.text),
                    "Capitalize the first word of a quoted sentence.",
                ));
            }
            if response || quotation {
                edits.push(single(
                    word.range(),
                    "punctuation.comma",
                    format!("{},", word.text),
                    if response {
                        "Separate the opening response from the rest of the sentence."
                    } else {
                        "Use a comma to introduce direct speech."
                    },
                ));
            }
            if let Some(period) = dialect.american_titles() {
                if matches!(word.text, "Mr" | "Mrs" | "Ms" | "Dr")
                    && next.text.chars().next().is_some_and(char::is_uppercase)
                {
                    if period && horizontal(gap) {
                        edits.push(single(
                            word.range(),
                            "punctuation.dialect-title",
                            format!("{}.", word.text),
                            "Use the usual title punctuation for your English dialect.",
                        ));
                    } else if !period && gap.strip_prefix('.').is_some_and(horizontal) {
                        edits.push(single(
                            word.start..word.end + 1,
                            "punctuation.dialect-title",
                            word.text.to_owned(),
                            "Use the usual title punctuation for your English dialect.",
                        ));
                    }
                }
            }
            if starts_sentence(gap, word)
                && next.is_lowercase()
                && next.text.len() > 1
                && !next.lower.contains('\'')
            {
                edits.push(single(
                    next.range(),
                    "punctuation.capitalize-sentence",
                    capitalize(next.text),
                    "Capitalize the first word of the new sentence.",
                ));
            }
        }

        let tail = text[word.end..].as_bytes();
        let spaces = tail
            .iter()
            .take_while(|ch| matches!(ch, b' ' | b'\t'))
            .count();
        let Some(&mark) = tail.get(spaces) else {
            continue;
        };
        if !matches!(mark, b',' | b';' | b':' | b'.' | b'?' | b'!') {
            continue;
        }

        let marks = tail[spaces..].iter().take_while(|ch| **ch == mark).count();
        let after = spaces + marks;
        let end = word.end + after;
        let immediate_word = next.is_some_and(|next| next.start == end);
        // Avoid URLs, times, namespace separators, mixed emphasis and deliberate ellipses.
        let missing_space = immediate_word
            && (matches!(mark, b',' | b';')
                || marks == 1
                    && next.is_some_and(|next| match mark {
                        // Adjacent dotted words only reach this point when the
                        // tokenizer recognized a prose sentence boundary.
                        b'.' => next.text.starts_with(char::is_uppercase) && word.text.len() > 2,
                        b'!' | b'?' => {
                            next.text.starts_with(char::is_uppercase)
                                && (next.text.len() > 1
                                    || next.text == "I"
                                        && words.get(index + 2).is_some_and(|verb| {
                                            horizontal(&text[next.end..verb.start])
                                                && pronoun_context(&verb.lower)
                                        }))
                        }
                        b':' => {
                            word.text.len() > 1
                                && next.text.len() > 1
                                && index > 0
                                && horizontal(&text[words[index - 1].end..word.start])
                        }
                        _ => false,
                    }));
        let double_stop = mark == b'.'
            && marks == 2
            && word.text.len() > 2
            && (index > 0 && horizontal(&text[words[index - 1].end..word.start]))
            && (end == text.len()
                || text[end..].starts_with(['\r', '\n'])
                || next.is_some_and(|n| {
                    horizontal(&text[end..n.start]) && n.text.starts_with(char::is_uppercase)
                }));
        let repetition = double_stop || marks > 1 && matches!(mark, b',' | b';');
        // Leave ellipses and intentional emphatic punctuation alone.
        if (marks > 1 && !repetition) || (spaces == 0 && !missing_space && !repetition) {
            continue;
        }

        let mut replacement = char::from(mark).to_string();
        if missing_space {
            replacement.push(' ');
        }
        edits.push(single(
            word.end..end,
            if repetition {
                "punctuation.repeated-separator"
            } else {
                "punctuation.spacing"
            },
            replacement,
            "Use one mark and the expected spacing around it.",
        ));
    }
}

// Accept a matching pair on one line. A quoted term in a sentence, such
// as 'She said "Hello" is a greeting', is not an introduction to speech.
fn speech_start(text: &str, first: &Word<'_>, gap: &str) -> bool {
    let close = match gap {
        " \"" | ", \"" => '"',
        " “" | ", “" => '”',
        " ‘" | ", ‘" => '’',
        " '" | ", '" => '\'',
        _ => return false,
    };
    let rest = &text[first.start..];
    for (pos, ch) in rest.char_indices().take(200) {
        if matches!(ch, '\r' | '\n' | '`' | '“' | '‘') {
            return false;
        }
        if ch != close {
            continue;
        }
        let after = &rest[pos + ch.len_utf8()..];
        if matches!(close, '\'' | '’')
            && rest[..pos].ends_with(char::is_alphabetic)
            && after.starts_with(char::is_alphabetic)
        {
            continue;
        }
        let quote = &rest[..pos];
        if after.strip_prefix(' ').is_some_and(|tail| {
            matches!(
                tail.split_whitespace().next(),
                Some("is" | "was" | "means" | "meant" | "refers" | "describes")
            )
        }) {
            return false;
        }
        if quote.ends_with(['?', '!', '.']) {
            return true;
        }
        // Allow greetings with sentence punctuation outside the quotation.
        return matches!(
            first.lower.as_str(),
            "hello" | "goodbye" | "thanks" | "yes" | "no"
        ) && (after.is_empty() || after.starts_with(['.', '!', '?', '\n', '\r']));
    }
    false
}

fn starts_time_clause(text: &str, words: &[Word<'_>], end: usize) -> bool {
    let start = end - 2;
    let clause = &words[start..=end];
    matches!(clause[0].text, "Before" | "After" | "When" | "Once")
        && matches!(clause[1].lower.as_str(), "we" | "you" | "i" | "they")
        && matches!(
            clause[2].text,
            "leave"
                | "arrive"
                | "start"
                | "finish"
                | "begin"
                | "meet"
                | "return"
                | "go"
                | "stop"
                | "land"
        )
        && (start == 0
            || crate::text::sentence_boundary(&text[words[start - 1].end..clause[0].start]))
        && !text[..clause[0].start].ends_with(['"', '“', '\'', '\x60'])
        && clause
            .windows(2)
            .all(|p| horizontal(&text[p[0].end..p[1].start]))
}

// The first edit wins when two rules change the same word. Include any
// sentence capitalization in that edit so it doesn't need a second pass.
pub(super) fn replacement_case(
    text: &str,
    words: &[Word<'_>],
    index: usize,
    replacement: &str,
    punctuation: bool,
) -> String {
    let word = &words[index];
    if punctuation
        && index > 0
        && word.is_lowercase()
        && starts_sentence(&text[words[index - 1].end..word.start], &words[index - 1])
    {
        capitalize(replacement)
    } else {
        crate::text::preserve_case(word.text, replacement)
    }
}

pub(super) fn starts_sentence(gap: &str, previous: &Word<'_>) -> bool {
    let Some(start) = gap.as_bytes().first() else {
        return false;
    };
    if !matches!(start, b'.' | b'?' | b'!') || !horizontal(&gap[1..]) {
        return false;
    }
    *start != b'.'
        || previous.lower.len() > 1
            && !matches!(
                previous.lower.as_str(),
                "mr" | "mrs"
                    | "ms"
                    | "mx"
                    | "dr"
                    | "prof"
                    | "sr"
                    | "jr"
                    | "st"
                    | "vs"
                    | "etc"
                    | "dept"
                    | "fig"
                    | "no"
                    | "inc"
                    | "ltd"
            )
}

pub(super) fn first_person_contraction(word: &str) -> bool {
    matches!(word, "i'm" | "i've" | "i'd" | "i'll")
}

pub(super) fn pronoun_context(word: &str) -> bool {
    matches!(
        word,
        "am" | "was"
            | "were"
            | "have"
            | "had"
            | "will"
            | "can"
            | "would"
            | "should"
            | "could"
            | "must"
            | "might"
            | "do"
            | "did"
            | "don't"
            | "dont"
            | "didn't"
            | "didnt"
            | "cant"
            | "can't"
            | "couldn't"
            | "shouldn't"
            | "won't"
            | "wouldn't"
            | "haven't"
            | "hadn't"
            | "cannot"
            | "loved"
            | "agree"
            | "love"
            | "like"
            | "hope"
            | "believe"
            | "understand"
            | "want"
            | "feel"
            | "appreciate"
            | "prefer"
            | "wish"
            | "sent"
            | "wrote"
            | "received"
            | "found"
            | "got"
            | "think"
            | "know"
            | "saw"
            | "said"
            | "wanted"
            | "need"
            | "went"
    )
}

fn single(
    range: std::ops::Range<usize>,
    rule: &'static str,
    change: String,
    explanation: &'static str,
) -> Edit {
    Edit::one(range, rule, "punctuation", change, explanation)
}
