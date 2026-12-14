use crate::language::{Language, han, prose_lines, sentences};
use crate::language_packs::{LanguagePack, PACKS};
use crate::text::{Word, horizontal, preserve_case, words};
use crate::{CheckerPreferences, Edit};
use std::ops::Range;

type Replacement = (&'static str, &'static str);

const FRENCH_SPELLING: &[Replacement] = &[
    ("parmis", "parmi"),
    ("acceuil", "accueil"),
    ("apparament", "apparemment"),
    ("addresse", "adresse"),
    ("language", "langage"),
    ("malgrés", "malgré"),
    ("néamoins", "néanmoins"),
    ("dévellopement", "développement"),
];
const SPANISH_SPELLING: &[Replacement] = &[
    ("tambien", "también"),
    ("desición", "decisión"),
    ("desiciones", "decisiones"),
    ("exámen", "examen"),
    ("espontaneo", "espontáneo"),
    ("espontanea", "espontánea"),
    ("aprovar", "aprobar"),
    ("prevensión", "prevención"),
    ("nececita", "necesita"),
];
const JAPANESE_SPELLING: &[Replacement] = &[
    ("シュミレーション", "シミュレーション"),
    ("コミニュケーション", "コミュニケーション"),
    ("シュミレート", "シミュレート"),
    ("アボガド", "アボカド"),
    ("こんにちわ、", "こんにちは、"),
];
const CHINESE_SPELLING: &[Replacement] = &[
    ("再接再历", "再接再厉"),
    ("三令五伸", "三令五申"),
    ("迫不急待", "迫不及待"),
    ("按步就班", "按部就班"),
    ("名列前矛", "名列前茅"),
    ("一如继往", "一如既往"),
    ("悬粱刺股", "悬梁刺股"),
];

const FRENCH_CLARITY: &[Replacement] = &[
    ("au jour d'aujourd'hui", "aujourd’hui"),
    ("dans le but de", "pour"),
    ("à l'heure actuelle", "actuellement"),
];
const SPANISH_CLARITY: &[Replacement] =
    &[("con la finalidad de", "para"), ("en el día de hoy", "hoy")];
const JAPANESE_CLARITY: &[Replacement] = &[
    ("利用することができます", "利用できます"),
    ("確認することができます", "確認できます"),
    ("提出することができます", "提出できます"),
    ("確認を行います", "確認します"),
];

pub(crate) fn check(text: &str, language: Language, preferences: &CheckerPreferences) -> Vec<Edit> {
    let mut edits = Vec::new();
    for (offset, line) in prose_lines(text) {
        if line.contains([
            '"', '“', '”', '„', '‚', '«', '»', '「', '」', '『', '』', '`', '@', '/', '\\', '<',
            '>', '=',
        ]) {
            continue;
        }
        for (range, finished) in sentences(line) {
            let sentence = &line[range.clone()];
            let mut local = Vec::new();
            match language {
                Language::French | Language::Spanish => {
                    latin(sentence, language, preferences, &mut local)
                }
                Language::Japanese | Language::Chinese => {
                    east_asian(sentence, language, preferences, &mut local)
                }
                Language::Additional(index) => {
                    check_pack(
                        sentence,
                        finished,
                        language,
                        &PACKS[index],
                        preferences,
                        &mut local,
                    );
                }
                Language::English => unreachable!(),
            }
            // An independent edit is shown first when the sentence needs a correction.
            if !matches!(language, Language::Additional(_))
                && finished
                && local.is_empty()
                && sentence.encode_utf16().count() <= 200
                && let Some(edit) = clarity(sentence, language)
            {
                local.push(edit);
            }
            for mut edit in local {
                edit.range =
                    offset + range.start + edit.range.start..offset + range.start + edit.range.end;
                edits.push(edit);
            }
        }
    }
    edits
}

fn phrase_spans<'a>(
    sentence: &'a str,
    tokens: &'a [Word<'a>],
    phrase: &'static str,
) -> impl Iterator<Item = Range<usize>> + 'a {
    tokens
        .windows(phrase.split_ascii_whitespace().count())
        .filter_map(move |group| {
            let match_words = group
                .iter()
                .zip(phrase.split_ascii_whitespace())
                .all(|(word, expected)| word.lower == expected);
            let match_gaps = group
                .windows(2)
                .all(|pair| horizontal(&sentence[pair[0].end..pair[1].start]));
            (match_words && match_gaps).then(|| group[0].start..group[group.len() - 1].end)
        })
}

fn check_pack(
    sentence: &str,
    finished: bool,
    language: Language,
    pack: &LanguagePack,
    preferences: &CheckerPreferences,
    edits: &mut Vec<Edit>,
) {
    let tokens = words(sentence);
    if preferences.spelling {
        for word in &tokens {
            if let Some(&(_, replacement)) =
                pack.spelling.iter().find(|&&(from, _)| from == word.lower)
            {
                spelling(
                    sentence,
                    word.range(),
                    language,
                    replacement,
                    preferences,
                    edits,
                );
            }
        }
    }
    if preferences.grammar {
        for &(from, to) in pack.grammar {
            for range in phrase_spans(sentence, &tokens, from) {
                edits.push(Edit::one(
                    range.clone(),
                    pack.rule_ids[1],
                    "grammar",
                    preserve_case(&sentence[range], to),
                    "Use the standard form for this expression.",
                ));
            }
        }
    }
    if preferences.punctuation {
        for pair in tokens.windows(2) {
            let range = pair[0].end..pair[1].start;
            let gap = &sentence[range.clone()];
            if gap != ", " && gap.trim_matches([' ', '\t', '\u{a0}', '\u{202f}']) == "," {
                edits.push(Edit::one(
                    range,
                    pack.rule_ids[2],
                    "punctuation",
                    ", ".to_owned(),
                    "Use one space after the comma.",
                ));
            }
        }
    }
    if !finished
        || !edits.is_empty()
        || tokens.len() < 4
        || sentence.encode_utf16().count() > 200
        || sentence.contains(['…', '[', ']', '(', ')'])
        || sentence.contains("...")
    {
        return;
    }
    // Limit style edits to one expression in a finished sentence so the rest stays verbatim.
    for &(from, to) in pack.clarity {
        if let Some(range) = phrase_spans(sentence, &tokens, from).next() {
            let mut replacement = sentence.to_owned();
            replacement.replace_range(range.clone(), &preserve_case(&sentence[range], to));
            edits.push(Edit::one(
                0..sentence.len(),
                pack.rule_ids[3],
                "clarity",
                replacement,
                "This shorter wording keeps the meaning of the finished sentence.",
            ));
            break;
        }
    }
}

fn latin(
    sentence: &str,
    language: Language,
    preferences: &CheckerPreferences,
    edits: &mut Vec<Edit>,
) {
    let tokens = words(sentence);
    let french = language == Language::French;
    let spellings = if french {
        FRENCH_SPELLING
    } else {
        SPANISH_SPELLING
    };
    if preferences.spelling {
        for (index, word) in tokens.iter().enumerate() {
            // In French "Language" may be an English name. Require a French determiner.
            if french
                && word.lower == "language"
                && !index.checked_sub(1).is_some_and(|i| {
                    matches!(tokens[i].lower.as_str(), "le" | "un" | "du" | "ce")
                        && horizontal(&sentence[tokens[i].end..word.start])
                })
            {
                continue;
            }
            if let Some(&(_, replacement)) = spellings.iter().find(|&&(from, _)| from == word.lower)
            {
                spelling(
                    sentence,
                    word.range(),
                    language,
                    replacement,
                    preferences,
                    edits,
                );
            }
        }
    }
    if preferences.grammar {
        for pair in tokens.windows(2) {
            let [first, second] = pair else {
                unreachable!()
            };
            if !horizontal(&sentence[first.end..second.start]) {
                continue;
            }
            let pair = (first.lower.as_str(), second.lower.as_str());
            let (word, replacement) = match (language, pair) {
                (Language::French, ("ils" | "elles", "est")) => (second, "sont"),
                (Language::French, ("nous", "somme")) => (second, "sommes"),
                (Language::French, ("tu", "est")) => (second, "es"),
                (Language::French, ("vous", "est")) => (second, "êtes"),
                (
                    Language::Spanish,
                    (
                        "hubieron",
                        "muchos" | "muchas" | "varios" | "varias" | "demasiados" | "demasiadas",
                    ),
                ) => (first, "hubo"),
                // In "uno de nosotros tiene", the subject is singular.
                (Language::Spanish, ("nosotros" | "nosotras", "tiene" | "tienen"))
                    if sentence[..first.start]
                        .trim()
                        .trim_start_matches(['¿', '¡'])
                        .is_empty() =>
                {
                    (second, "tenemos")
                }
                (Language::Spanish, ("nosotros" | "nosotras", "están")) => (second, "estamos"),
                (Language::Spanish, ("ellos" | "ellas", "somos")) => (second, "son"),
                _ => continue,
            };
            edits.push(Edit::one(
                word.range(),
                rule(language, "grammar"),
                "grammar",
                preserve_case(word.text, replacement),
                "Use the verb form that agrees in this context.",
            ));
        }
    }
    if preferences.punctuation {
        for (index, _) in sentence.match_indices(',') {
            let before = &sentence[..index];
            let after = &sentence[index + 1..];
            let trimmed = before.trim_end_matches([' ', '\t', '\u{a0}', '\u{202f}']);
            if trimmed.ends_with(char::is_alphabetic)
                && after.trim_start().starts_with(char::is_alphabetic)
                && (trimmed.len() != index || after.starts_with(char::is_alphabetic))
            {
                let end = index + 1 + after.len() - after.trim_start().len();
                edits.push(Edit::one(
                    trimmed.len()..end,
                    rule(language, "punctuation"),
                    "punctuation",
                    ", ".to_owned(),
                    "Use one space after the comma.",
                ));
            }
        }
        if !french {
            spanish_question(sentence, &tokens, edits);
        }
    }
}

fn spanish_question(sentence: &str, tokens: &[Word<'_>], edits: &mut Vec<Edit>) {
    let Some(first) = tokens.first() else { return };
    if sentence.ends_with('?')
        && !sentence.contains(['¿', ',', ':', ';', '(', ')', '[', ']', '…'])
        && matches!(
            first.lower.as_str(),
            "qué"
                | "cómo"
                | "cuándo"
                | "dónde"
                | "cuál"
                | "cuáles"
                | "quién"
                | "cuánto"
                | "cuántos"
                | "cuántas"
        )
    {
        edits.push(Edit::one(
            first.range(),
            "es-punctuation",
            "punctuation",
            format!("¿{}", first.text),
            "Add the opening question mark.",
        ));
    }
}

fn east_asian(
    sentence: &str,
    language: Language,
    preferences: &CheckerPreferences,
    edits: &mut Vec<Edit>,
) {
    let japanese = language == Language::Japanese;
    if preferences.spelling {
        for &(from, to) in if japanese {
            JAPANESE_SPELLING
        } else {
            CHINESE_SPELLING
        } {
            for (index, _) in sentence.match_indices(from) {
                spelling(
                    sentence,
                    index..index + from.len(),
                    language,
                    to,
                    preferences,
                    edits,
                );
            }
        }
    }
    if preferences.grammar {
        let patterns: &[Replacement] = if japanese {
            &[("をを", "を"), ("にに行き", "に行き")]
        } else {
            &[
                ("他们俩个", "他们俩"),
                ("我们俩个", "我们俩"),
                ("你们俩个", "你们俩"),
                ("这是是", "这是"),
                ("我是是", "我是"),
            ]
        };
        for &(from, to) in patterns {
            for (index, _) in sentence.match_indices(from) {
                let end = index + from.len();
                // "俩" can be followed by a word starting with "个", as in "我们俩个子都很高".
                if from.ends_with("俩个")
                    && !sentence[end..]
                        .starts_with(['都', '已', '一', '刚', '明', '先', '正', '会'])
                {
                    continue;
                }
                edits.push(Edit::one(
                    index..end,
                    rule(language, "grammar"),
                    "grammar",
                    to.to_owned(),
                    "Remove the redundant particle or word.",
                ));
            }
        }
    }
    if preferences.punctuation
        && let Some(before) = sentence.strip_suffix('.')
        && !before.ends_with('.')
        && before.ends_with(|ch| han(ch) || japanese && matches!(ch, 'ぁ'..='ゖ' | 'ァ'..='ヺ'))
    {
        edits.push(Edit::one(
            before.len()..sentence.len(),
            rule(language, "punctuation"),
            "punctuation",
            "。".to_owned(),
            "Use the full-width sentence-ending period in this passage.",
        ));
    }
}

fn spelling(
    sentence: &str,
    range: Range<usize>,
    language: Language,
    replacement: &str,
    preferences: &CheckerPreferences,
    edits: &mut Vec<Edit>,
) {
    let original = &sentence[range.clone()];
    if preferences
        .personal_words
        .iter()
        .any(|word| word.to_lowercase() == original.trim_end_matches('、').to_lowercase())
    {
        return;
    }
    edits.push(Edit::one(
        range,
        rule(language, "spelling"),
        "spelling",
        preserve_case(original, replacement),
        "Use the standard spelling for this expression.",
    ));
}

fn clarity(sentence: &str, language: Language) -> Option<Edit> {
    if sentence.contains(['…', '[', ']', '(', ')']) || sentence.contains("...") {
        return None;
    }
    let patterns = match language {
        Language::French => FRENCH_CLARITY,
        Language::Spanish => SPANISH_CLARITY,
        Language::Japanese => JAPANESE_CLARITY,
        _ => return None,
    };
    let tokens = words(sentence);
    if language != Language::Japanese && tokens.len() < 5 {
        return None;
    }
    let mut changes = Vec::new();
    for &(from, to) in patterns {
        if language == Language::Japanese {
            // Match affirmative, sentence-final phrases so the claim and level of politeness stay intact.
            let body = sentence.strip_suffix('。')?;
            if body.ends_with(from) {
                changes.push((body.len() - from.len()..body.len(), to));
            }
        } else {
            let needle: Vec<_> = from.split_whitespace().collect();
            for group in tokens.windows(needle.len()) {
                if group
                    .iter()
                    .zip(&needle)
                    .all(|(word, term)| word.lower == *term)
                    && group
                        .windows(2)
                        .all(|pair| horizontal(&sentence[pair[0].end..pair[1].start]))
                    && group.last().unwrap().end < tokens.last().unwrap().end
                {
                    changes.push((group[0].start..group.last().unwrap().end, to));
                }
            }
        }
    }
    if changes.is_empty() {
        return None;
    }
    changes.sort_by_key(|(range, _)| range.start);
    let mut replacement = sentence.to_owned();
    for (range, to) in changes.into_iter().rev() {
        replacement.replace_range(range.clone(), &preserve_case(&sentence[range], to));
    }
    Some(Edit::one(
        0..sentence.len(),
        rule(language, "clarity"),
        "clarity",
        replacement,
        "This shorter wording keeps the meaning of the finished sentence.",
    ))
}

fn rule(language: Language, category: &str) -> &'static str {
    match (language, category) {
        (Language::French, "spelling") => "fr-spelling",
        (Language::French, "grammar") => "fr-agreement",
        (Language::French, "punctuation") => "fr-punctuation",
        (Language::French, "clarity") => "fr-clarity",
        (Language::Spanish, "spelling") => "es-spelling",
        (Language::Spanish, "grammar") => "es-agreement",
        (Language::Spanish, "punctuation") => "es-punctuation",
        (Language::Spanish, "clarity") => "es-clarity",
        (Language::Japanese, "spelling") => "ja-spelling",
        (Language::Japanese, "grammar") => "ja-particle",
        (Language::Japanese, "punctuation") => "ja-punctuation",
        (Language::Japanese, "clarity") => "ja-clarity",
        (Language::Chinese, "spelling") => "zh-spelling",
        (Language::Chinese, "grammar") => "zh-grammar",
        (Language::Chinese, "punctuation") => "zh-punctuation",
        (Language::Additional(index), "spelling") => PACKS[index].rule_ids[0],
        _ => unreachable!(),
    }
}
