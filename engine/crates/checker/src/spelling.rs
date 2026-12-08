use std::sync::OnceLock;

use crate::{
    Edit,
    dialect::Dialect,
    text::{Word, preserve_case},
};
use std::collections::HashSet;

const MAX_REPLACEMENTS: usize = 4;
const MAX_SUGGESTION_TIER: u8 = 60;
const ALPHABET: &[u8] = b"abcdefghijklmnopqrstuvwxyz'";
const LEXICON: &str = include_str!("../lexicon/english.tsv");
const REGIONS: &[u8] = include_bytes!("../lexicon/regions.bin");

struct Lexeme {
    word: &'static str,
    tier: u8,
    regions: u8,
}

fn lexicon() -> &'static [Lexeme] {
    static WORDS: OnceLock<Vec<Lexeme>> = OnceLock::new();
    WORDS.get_or_init(|| {
        LEXICON
            .lines()
            .enumerate()
            .map(|(index, entry)| {
                let (word, tier) = entry.split_once('\t').expect("word list entry");
                Lexeme {
                    word,
                    tier: tier.parse().expect("word list tier"),
                    regions: REGIONS[index],
                }
            })
            .collect()
    })
}

fn lookup(word: &str) -> Option<&'static Lexeme> {
    let entries = lexicon();
    let index = entries
        .binary_search_by_key(&word, |entry| entry.word)
        .ok()?;
    Some(&entries[index])
}

fn known(word: &str) -> bool {
    lookup(word).is_some()
        || word
            .strip_suffix("'s")
            .is_some_and(|base| lookup(base).is_some())
}

pub fn check(
    words: &[Word<'_>],
    dialect: Dialect,
    personal_words: &[String],
    edits: &mut Vec<Edit>,
) {
    let personal: HashSet<_> = personal_words
        .iter()
        .map(|word| word.to_lowercase().replace('’', "'"))
        .collect();
    for token in words {
        if personal.contains(&token.lower) || dialect.local_word(&token.lower) {
            continue;
        }
        // Restrict dialect changes to prose rather than title-cased institutional names.
        if token.is_lowercase() {
            if let Some(replacement) = dialect.spelling(&token.lower) {
                edits.push(Edit::one(
                    token.range(),
                    "spelling.dialect",
                    "spelling",
                    preserve_case(token.text, replacement),
                    "Use the preferred form for your English dialect.",
                ));
                continue;
            }
        }
        if !(3..=32).contains(&token.text.len())
            || !token.is_lowercase()
            || !token
                .lower
                .bytes()
                .all(|byte| byte.is_ascii_lowercase() || byte == b'\'')
            || known(&token.lower)
        {
            continue;
        }

        let mut ranked = replacements(&token.lower, dialect);
        if token.text.contains('’') {
            for replacement in &mut ranked {
                *replacement = replacement.replace('\'', "’");
            }
        }
        if !ranked.is_empty() {
            edits.push(Edit {
                range: token.range(),
                rule: "spelling.unknown-word",
                category: "spelling",
                replacements: ranked,
                explanation:
                    "Check this spelling. Alternatives are ranked by similarity and word-list tier."
                        .into(),
            });
        }
    }
}

fn replacements(word: &str, dialect: Dialect) -> Vec<String> {
    let original = word.as_bytes();
    let mut candidates = Vec::new();
    let mut buffer = Vec::with_capacity(original.len() + 1);
    let mut consider = |bytes: &[u8], cost: u8| {
        let candidate = std::str::from_utf8(bytes).expect("ASCII spelling candidate");
        if let Some(entry) = lookup(candidate).filter(|entry| {
            entry.tier <= MAX_SUGGESTION_TIER
                && (dialect == Dialect::Neutral
                    || (entry.regions & dialect as u8 != 0
                        && dialect.spelling(candidate).is_none()))
        }) {
            candidates.push((entry.tier + cost, cost, entry.word));
        }
    };

    for (index, byte) in original.iter().copied().enumerate() {
        buffer.clear();
        buffer.extend_from_slice(&original[..index]);
        buffer.extend_from_slice(&original[index + 1..]);
        let repeated =
            index > 0 && original[index - 1] == byte || original.get(index + 1) == Some(&byte);
        consider(&buffer, if repeated { 2 } else { 6 });
        if index + 1 < original.len() && original[index + 1] != byte {
            buffer.clear();
            buffer.extend_from_slice(original);
            buffer.swap(index, index + 1);
            consider(&buffer, 0);
        }

        buffer.clear();
        buffer.extend_from_slice(original);
        for replacement in ALPHABET
            .iter()
            .copied()
            .filter(|replacement| *replacement != byte)
        {
            buffer[index] = replacement;
            consider(
                &buffer,
                if neighboring_keys(byte, replacement) {
                    8
                } else {
                    12
                },
            );
        }
    }

    for index in 0..=original.len() {
        buffer.clear();
        buffer.extend_from_slice(&original[..index]);
        buffer.push(0);
        buffer.extend_from_slice(&original[index..]);
        for insertion in ALPHABET.iter().copied() {
            buffer[index] = insertion;
            let repeated = index > 0 && original[index - 1] == insertion
                || original.get(index) == Some(&insertion);
            consider(&buffer, if repeated { 2 } else { 6 });
        }
    }

    candidates.sort_unstable();
    let mut ranked = Vec::new();
    for (_, _, word) in candidates {
        if ranked.iter().all(|previous| previous != word) {
            ranked.push(word.to_owned());
            if ranked.len() == MAX_REPLACEMENTS {
                break;
            }
        }
    }
    ranked
}

fn neighboring_keys(first: u8, other: u8) -> bool {
    [b"qwertyuiop".as_slice(), b"asdfghjkl", b"zxcvbnm"]
        .iter()
        .any(|row| {
            row.windows(2)
                .any(|pair| pair == [first, other] || pair == [other, first])
        })
}
