use std::ops::Range;

pub struct Word<'a> {
    pub start: usize,
    pub end: usize,
    pub text: &'a str,
    pub lower: String,
}

impl Word<'_> {
    pub fn is_lowercase(&self) -> bool {
        self.text.chars().all(|ch| !ch.is_uppercase())
    }

    pub fn range(&self) -> Range<usize> {
        self.start..self.end
    }
}

pub fn words(text: &str) -> Vec<Word<'_>> {
    let mut words = Vec::new();
    let mut offset = 0;
    let mut code = false;
    for chunk in text.split_inclusive(char::is_whitespace) {
        if !code
            && !chunk.contains('\x60')
            && (!structured(chunk) || joined_sentences(text, offset, chunk, words.last()))
        {
            scan_chunk(text, offset, chunk, &mut words);
        }
        if chunk.bytes().filter(|byte| *byte == b'\x60').count() % 2 != 0 {
            code = !code;
        }
        offset += chunk.len();
    }
    words
}

// Dotted tokens are usually addresses or identifiers. Only reopen a plain
// sentence ending followed by a recognizable capitalized opening in prose.
fn joined_sentences(text: &str, offset: usize, chunk: &str, prior: Option<&Word<'_>>) -> bool {
    let Some((end, start)) = chunk.trim_end().split_once('.') else {
        return false;
    };
    let Some(prev) = prior else { return false };
    if end.len() < 3
        || !end.bytes().all(|b| b.is_ascii_lowercase())
        || !horizontal(&text[prev.end..offset])
        || matches!(
            prev.lower.as_str(),
            "visit" | "open" | "see" | "file" | "domain" | "url" | "website" | "at" | "from"
        )
        || !(end.ends_with("ed")
            || end.ends_with("ing")
            || matches!(
                end,
                "ready"
                    | "here"
                    | "there"
                    | "home"
                    | "late"
                    | "now"
                    | "today"
                    | "tomorrow"
                    | "yesterday"
                    | "done"
                    | "fine"
                    | "soon"
                    | "time"
                    | "report"
                    | "work"
                    | "back"
            ))
    {
        return false;
    }
    if matches!(start, "Thanks!" | "Thanks.") {
        return true;
    }
    matches!(
        start,
        "I" | "We"
            | "They"
            | "You"
            | "He"
            | "She"
            | "It"
            | "The"
            | "This"
            | "That"
            | "Please"
            | "I'll"
            | "We'll"
            | "I'm"
            | "We're"
            | "They'll"
            | "You'll"
            | "It's"
    ) && text[offset + chunk.len()..].starts_with(char::is_lowercase)
}

fn structured(chunk: &str) -> bool {
    let core = chunk.trim().trim_matches(|ch: char| {
        matches!(
            ch,
            '.' | ',' | '!' | '?' | ';' | ':' | '"' | '“' | '”' | '(' | ')' | '[' | ']'
        )
    });
    core.is_empty()
        || core.contains(['@', '#', '_', '/', '\\', '=', '<', '>', '{', '}'])
        || core.contains("()")
        || core.as_bytes().windows(3).any(|bytes| {
            bytes[1] == b'.' && bytes[0].is_ascii_alphanumeric() && bytes[2].is_ascii_alphanumeric()
        })
        || core.as_bytes().windows(2).any(|bytes| {
            (bytes[0].is_ascii_alphabetic() && bytes[1].is_ascii_digit())
                || (bytes[0].is_ascii_digit() && bytes[1].is_ascii_alphabetic())
        })
}

fn scan_chunk<'a>(text: &'a str, offset: usize, chunk: &str, words: &mut Vec<Word<'a>>) {
    let mut input = chunk.char_indices().peekable();
    while let Some((index, first)) = input.next() {
        if !alphabetic(first) {
            continue;
        }
        let mut end = index + first.len_utf8();
        while let Some(&(_, ch)) = input.peek() {
            if alphabetic(ch) {
                end += ch.len_utf8();
                input.next();
            } else if matches!(ch, '\'' | '’') {
                input.next();
                if input.peek().is_some_and(|(_, next)| alphabetic(*next)) {
                    end += ch.len_utf8();
                } else {
                    break;
                }
            } else {
                break;
            }
        }
        let start = offset + index;
        let end = offset + end;
        let spelling = &text[start..end];
        words.push(Word {
            start,
            end,
            text: spelling,
            lower: if spelling.is_ascii() {
                spelling.to_ascii_lowercase()
            } else {
                spelling.to_lowercase().replace('’', "'")
            },
        });
    }
}

fn alphabetic(ch: char) -> bool {
    ch.is_alphabetic()
        || matches!(ch,
            '\u{0300}'..='\u{036f}' | '\u{0900}'..='\u{0903}' | '\u{093a}'..='\u{093c}'
            | '\u{093e}'..='\u{094f}' | '\u{0951}'..='\u{0957}' | '\u{0962}'..='\u{0963}')
}

pub fn horizontal(gap: &str) -> bool {
    !gap.is_empty() && gap.bytes().all(|byte| matches!(byte, b' ' | b'\t'))
}

pub fn sentence_boundary(gap: &str) -> bool {
    gap.contains(['.', '?', '!', '\n', '\r'])
}

pub fn prose_sentences(text: &str) -> Vec<Range<usize>> {
    let mut ranges = Vec::new();
    for (offset, line) in crate::language::unquoted_lines(text) {
        let trimmed = line.trim_start();
        if !line.contains([
            '"', '“', '”', '‘', '«', '»', '`', '@', '<', '>', '\\', '/', '\t',
        ]) && !line.contains(" '")
            && !trimmed.starts_with(['\'', '#', '*', '-', '•'])
        {
            let mut start = 0;
            for (index, mark) in line
                .char_indices()
                .filter(|(_, ch)| matches!(ch, '.' | '?' | '!'))
            {
                let end = index + mark.len_utf8();
                let tail = &line[end..];
                if !tail.is_empty() && !tail.starts_with(char::is_whitespace) {
                    continue;
                }
                if mark == '.' && abbreviation(&line[start..index], tail.trim_start()) {
                    continue;
                }
                let candidate = &line[start..end];
                // A leading emoji in a chat message isn't part of a rewrite.
                // Leave list markers, quotation marks and code boundaries alone.
                let sentence = candidate.trim_start().trim_start_matches(|ch| {
                    matches!(ch, '\u{1f300}'..='\u{1faff}' | '\u{2600}'..='\u{27bf}'
                        | '\u{fe0f}' | '\u{200d}' | ' ')
                });
                let leading = candidate.len() - sentence.len();
                // Bound host range lookup and leave drafts without terminal punctuation alone.
                if sentence.encode_utf16().count() <= 200
                    && sentence.starts_with(char::is_uppercase)
                    && !sentence.contains("...")
                {
                    ranges.push(offset + start + leading..offset + end);
                }
                start = end;
            }
        }
    }
    ranges
}

pub(crate) fn abbreviation(before: &str, after: &str) -> bool {
    if after.is_empty() {
        return false;
    }
    let last = before
        .split_whitespace()
        .next_back()
        .unwrap_or("")
        .to_ascii_lowercase();
    if matches!(last.as_str(), "a.m" | "p.m") {
        // Recognize a following sentence while keeping "p.m. ET" and "p.m. tomorrow" together.
        let next = after.split_whitespace().next().unwrap_or("");
        return !next.starts_with(char::is_uppercase)
            || matches!(
                next.trim_end_matches(['.', ',', '!', '?']),
                "ET" | "CT" | "MT" | "PT" | "EST" | "CST" | "MST" | "PST" | "UTC" | "GMT" | "IST"
            );
    }
    last.chars().count() == 1
        || last.contains('.')
        || matches!(
            last.as_str(),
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
                | "inc"
                | "ltd"
                | "dept"
                | "fig"
        )
}

pub fn preserve_case(original: &str, replacement: &str) -> String {
    if original.chars().count() > 1
        && original.chars().all(|ch| !ch.is_lowercase())
        && original.chars().any(char::is_uppercase)
    {
        replacement.to_uppercase()
    } else if original.chars().next().is_some_and(char::is_uppercase) {
        capitalize(replacement)
    } else {
        replacement.to_owned()
    }
}

pub fn capitalize(word: &str) -> String {
    let mut chars = word.chars();
    let Some(first) = chars.next() else {
        return String::new();
    };
    first.to_uppercase().chain(chars).collect()
}
