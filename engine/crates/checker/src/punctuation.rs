use crate::{
    Edit,
    dialect::Dialect,
    text::{Word, capitalize, horizontal},
};

pub fn check(text: &str, words: &[Word<'_>], dialect: Dialect, edits: &mut Vec<Edit>) {
    for (index, word) in words.iter().enumerate() {
        let next = words.get(index + 1);
        if word.text.starts_with('i')
            && (matches!(word.lower.as_str(), "i'm" | "i've" | "i'd" | "i'll")
                || word.lower == "i"
                    && next.is_some_and(|next| {
                        pronoun_context(&next.lower) && horizontal(&text[word.end..next.start])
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
        let missing_space = matches!(mark, b',' | b';') && immediate_word;
        let repetition = marks > 1 && matches!(mark, b',' | b';');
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

fn starts_sentence(gap: &str, previous: &Word<'_>) -> bool {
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

fn pronoun_context(word: &str) -> bool {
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
