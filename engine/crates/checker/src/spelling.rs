use std::sync::OnceLock;

use crate::{
    Edit,
    dialect::Dialect,
    text::{Word, preserve_case},
};
use std::collections::{HashMap, HashSet};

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

// Accept modern terms without promoting them as corrections for other words.
fn modern_term(word: &str) -> bool {
    matches!(
        word,
        "app"
            | "apps"
            | "asap"
            | "faq"
            | "faqs"
            | "backend"
            | "backends"
            | "frontend"
            | "frontends"
            | "repo"
            | "repos"
            | "wifi"
            | "bio"
            | "bios"
            | "vpn"
            | "vpns"
            | "api"
            | "apis"
            | "usb"
            | "url"
            | "urls"
            | "otp"
            | "otps"
            | "json"
            | "yaml"
            | "csv"
            | "css"
            | "ios"
            | "sdk"
            | "sdks"
            | "pdf"
            | "pdfs"
            | "html"
            | "xml"
            | "http"
            | "https"
            | "sql"
    )
}

pub(crate) fn known(word: &str) -> bool {
    modern_term(word.strip_suffix("'s").unwrap_or(word))
        || lookup(word).is_some()
        || word
            .strip_suffix("'s")
            .is_some_and(|base| lookup(base).is_some())
}

pub fn check(
    text: &str,
    punctuation: bool,
    words: &[Word<'_>],
    dialect: Dialect,
    personal_words: &[String],
    edits: &mut Vec<Edit>,
) {
    let personal: HashSet<_> = personal_words
        .iter()
        .map(|word| word.to_lowercase().replace('’', "'"))
        .collect();
    // Never retain user terms across requests or between profiles. Cache misses too.
    let mut cache = HashMap::<&str, Vec<String>>::new();
    for (index, token) in words.iter().enumerate() {
        let previous = index.checked_sub(1).map(|i| &words[i]);
        let starts_sentence = previous
            .is_some_and(|p| crate::punctuation::starts_sentence(&text[p.end..token.start], p));
        // A title-cased form inside prose may be a surname (for example, Dr. Teh).
        if !token.is_lowercase()
            && token.start != 0
            && !text[..token.start].ends_with(['\n', '\r'])
            && !starts_sentence
        {
            continue;
        }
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
        if let Some(preferred) = common_typo(&token.lower)
            && (token.is_lowercase() || token.text == crate::text::capitalize(&token.lower))
        {
            let cased = |candidate: &str| {
                if punctuation && starts_sentence {
                    crate::text::capitalize(candidate)
                } else {
                    preserve_case(token.text, candidate)
                }
            };
            let mut ranked = vec![cased(preferred)];
            let alternatives = cache
                .entry(&token.lower)
                .or_insert_with(|| replacements(&token.lower, dialect));
            ranked.extend(
                alternatives
                    .iter()
                    .filter(|candidate| candidate.as_str() != preferred)
                    .take(MAX_REPLACEMENTS - 1)
                    .map(|candidate| cased(candidate)),
            );
            edits.push(Edit {
                range: token.range(),
                rule: "spelling.unknown-word",
                category: "spelling",
                replacements: ranked,
                explanation: if preferred == "a lot" {
                    "Write “a lot” as two words when describing an amount."
                } else {
                    "This looks like a common misspelling. Check the suggested spelling."
                }
                .into(),
            });
            continue;
        }
        // A disabled apostrophe fix must not return as a spelling edit, including
        // unrelated alternatives such as "five" for "ive".
        if crate::context::modal_contraction(&token.lower).is_some()
            || crate::context::question_contraction(text, words, index)
            || previous.is_some_and(|subject| {
                (crate::context::negative_contraction(&subject.lower, token.text).is_some()
                    || crate::context::negative_agreement(&subject.lower, token.text).is_some())
                    && crate::text::horizontal(&text[subject.end..token.start])
            })
            || !punctuation
                && matches!(
                    token.lower.as_str(),
                    "ive"
                        | "youve"
                        | "weve"
                        | "theyve"
                        | "youre"
                        | "theyre"
                        | "hows"
                        | "dont"
                        | "didnt"
                        | "doesnt"
                        | "couldnt"
                        | "shouldnt"
                        | "wouldnt"
                        | "isnt"
                        | "arent"
                        | "wasnt"
                        | "werent"
                        | "hasnt"
                        | "havent"
                        | "hadnt"
                        | "mustnt"
                        | "mightnt"
                        | "neednt"
                )
        {
            continue;
        }
        // First-person contractions are corrected by the capitalization rule.
        // Never turn "i'll" into "ill" or "i'd" into "id" when that rule is off.
        if crate::punctuation::first_person_contraction(&token.lower)
            || token.lower == "cafe"
            || !(3..=32).contains(&token.text.len())
            || !token.is_lowercase()
            || !token
                .lower
                .bytes()
                .all(|byte| byte.is_ascii_lowercase() || byte == b'\'')
            || known(&token.lower)
        {
            continue;
        }

        let mut ranked = if let Some(previous) = cache.get(token.lower.as_str()) {
            previous.clone()
        } else {
            let candidates = replacements(&token.lower, dialect);
            if cache.len() < 256 {
                cache.insert(&token.lower, candidates.clone());
            }
            candidates
        };
        if token.text.contains('’') {
            for replacement in &mut ranked {
                *replacement = replacement.replace('\'', "’");
            }
        }
        if punctuation && starts_sentence {
            for candidate in &mut ranked {
                *candidate = crate::text::capitalize(candidate);
            }
        }
        if !ranked.is_empty() {
            edits.push(Edit {
                range: token.range(),
                rule: "spelling.unknown-word",
                category: "spelling",
                replacements: ranked,
                explanation:
                    "This spelling is unfamiliar. Choose a similar word or add it to your dictionary."
                        .into(),
            });
        }
    }
}

// Only extend checking to title case for high-confidence errors. Preserve names and acronyms.
fn common_typo(word: &str) -> Option<&'static str> {
    Some(match word {
        "alot" => "a lot",
        "teh" => "the",
        "maintanance" | "maintenence" => "maintenance",
        "definately" | "definatly" | "definetly" => "definitely",
        "seperate" => "separate",
        "recipts" => "receipts",
        "occured" => "occurred",
        "embarass" => "embarrass",
        "accomodate" | "acommodate" => "accommodate",
        "neccessary" | "necesary" => "necessary",
        "sucessful" | "successfull" => "successful",
        "tommorow" | "tomorow" => "tomorrow",
        "writting" => "writing",
        _ => return None,
    })
}

fn replacements(word: &str, dialect: Dialect) -> Vec<String> {
    let original = word.as_bytes();
    // Productive verbs are often missing from the word list. Keep a plausible
    // stem intact unless there is a strong typo signal, such as a doubled letter.
    let derived_ing = word
        .strip_suffix("ing")
        .is_some_and(|stem| stem.len() >= 4 && !stem.ends_with('e') && known(stem));
    let past_tense = word.len() >= 6 && word.ends_with("ed");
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
            // Avoid obscure guesses based only on a weak substitution or deletion.
            if (cost >= 6 && entry.tier >= 50) || (derived_ing && cost > 2) {
                return;
            }
            // A literal "ed" also occurs in roots such as "need" and "succeed".
            // Prefer a genuine inflection over those roots on ambiguous edits.
            let regular_past = past_tense
                && candidate.ends_with("ed")
                && (candidate.strip_suffix("ed").is_some_and(known)
                    || candidate.strip_suffix('d').is_some_and(known));
            let suffix_penalty = if past_tense && !regular_past && cost > 0 {
                12
            } else {
                0
            };
            candidates.push((entry.tier + cost + suffix_penalty, cost, entry.word));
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
