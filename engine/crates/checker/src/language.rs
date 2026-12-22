use crate::language_packs::PACKS;
use crate::text::{Word, abbreviation, words};
use std::collections::{HashMap, HashSet};
use std::ops::Range;
use std::sync::OnceLock;

#[derive(Clone, Copy, PartialEq, Eq)]
pub(crate) enum Language {
    English,
    French,
    Spanish,
    Japanese,
    Chinese,
    Additional(usize),
}

impl Language {
    pub(crate) fn from_tag(tag: &str) -> Option<Self> {
        match tag.to_ascii_lowercase().as_str() {
            "zh" | "zh-cn" | "zh-sg" | "zh-hans" | "zh-hans-cn" => Some(Self::Chinese),
            tag => match tag.split('-').next()? {
                "en" => Some(Self::English),
                "fr" => Some(Self::French),
                "es" => Some(Self::Spanish),
                "ja" => Some(Self::Japanese),
                tag => {
                    let normalized = match tag {
                        "no" => "nb",
                        "fil" => "tl",
                        _ => tag,
                    };
                    PACKS
                        .iter()
                        .position(|pack| pack.tag == normalized)
                        .map(Self::Additional)
                }
            },
        }
    }

    pub(crate) fn tag(self) -> &'static str {
        match self {
            Self::English => "en",
            Self::French => "fr",
            Self::Spanish => "es",
            Self::Japanese => "ja",
            Self::Chinese => "zh-Hans",
            Self::Additional(index) => PACKS[index].tag,
        }
    }
}

pub(crate) struct Passage {
    pub range: Range<usize>,
    pub language: Option<Language>,
}

pub(crate) fn passages(text: &str) -> Vec<Passage> {
    let mut passages: Vec<Passage> = Vec::new();
    for (offset, line) in prose_lines(text) {
        for (range, _) in sentences(line) {
            let language = detect(&line[range.clone()]);
            let range = offset + range.start..offset + range.end;
            if let Some(previous) = passages.last_mut().filter(|previous| {
                previous.language == language
                    && text[previous.range.end..range.start].trim().is_empty()
            }) {
                previous.range.end = range.end;
            } else {
                passages.push(Passage { range, language });
            }
        }
    }
    passages
}

// A fixed locale skips detection, but must respect the same code and reply
// boundaries. Keep adjacent prose together for rules that use paragraph context.
pub(crate) fn fixed_passages(text: &str, language: Option<Language>) -> Vec<Passage> {
    let mut passages: Vec<Passage> = Vec::new();
    for (start, line) in unquoted_lines(text) {
        let end = start + line.len();
        if let Some(previous) = passages.last_mut().filter(|p| p.range.end == start) {
            previous.range.end = end;
        } else {
            passages.push(Passage {
                range: start..end,
                language,
            });
        }
    }
    // Preserve the requested language even for an empty or entirely protected draft.
    if passages.is_empty() {
        passages.push(Passage {
            range: 0..0,
            language,
        });
    }
    passages
}

pub(crate) fn prose_lines(text: &str) -> impl Iterator<Item = (usize, &str)> {
    unquoted_lines(text).filter(|(_, line)| !line.trim_start().starts_with(['#', '`']))
}

pub(crate) fn unquoted_lines(text: &str) -> impl Iterator<Item = (usize, &str)> {
    let mut offset = 0;
    let mut open_fence = None;
    text.split_inclusive(['\r', '\n']).filter_map(move |line| {
        let start = offset;
        offset += line.len();
        let trimmed = line.trim_start();
        let fence = fence_marker(trimmed);
        if let Some((marker, width)) = open_fence {
            if fence.is_some_and(|(end, size)| {
                end == marker && size >= width && trimmed[size..].trim().is_empty()
            }) {
                open_fence = None;
            }
            return None;
        }
        if fence.is_some() {
            open_fence = fence;
            return None;
        }
        (!trimmed.starts_with('>')).then_some((start, line))
    })
}

fn fence_marker(line: &str) -> Option<(u8, usize)> {
    let marker = *line.as_bytes().first()?;
    if !matches!(marker, b'`' | b'~') {
        return None;
    }
    let width = line.bytes().take_while(|&byte| byte == marker).count();
    (width >= 3).then_some((marker, width))
}

pub(crate) fn sentences(line: &str) -> Vec<(Range<usize>, bool)> {
    let mut ranges = Vec::new();
    let mut start = 0;
    let mut quoted = None;
    let mut code = false;
    for (index, mark) in line.char_indices() {
        if mark == '`' {
            code = !code;
        }
        if code {
            continue;
        }
        if let Some(close) = quoted {
            if mark == close {
                quoted = None;
            }
            continue;
        }
        quoted = match mark {
            '"' => Some('"'),
            '“' => Some('”'),
            '«' => Some('»'),
            '„' => Some('“'),
            '‚' => Some('‘'),
            '「' => Some('」'),
            '『' => Some('』'),
            _ => None,
        };
        if !matches!(mark, '.' | '?' | '!' | '。' | '？' | '！' | '।') {
            continue;
        }
        let end = index + mark.len_utf8();
        let tail = &line[end..];
        if mark.is_ascii()
            && (!tail.is_empty() && !tail.starts_with(char::is_whitespace)
                || mark == '.' && abbreviation(&line[start..index], tail.trim_start()))
        {
            continue;
        }
        push_sentence(
            line,
            start..end,
            mark != '.' || !line[..index].ends_with('.'),
            &mut ranges,
        );
        start = end;
    }
    push_sentence(line, start..line.len(), false, &mut ranges);
    ranges
}

fn push_sentence(
    text: &str,
    range: Range<usize>,
    finished: bool,
    ranges: &mut Vec<(Range<usize>, bool)>,
) {
    let trimmed = text[range.clone()].trim();
    if !trimmed.is_empty() {
        let end = range.start + text[range.clone()].trim_end().len();
        // Keep the original leading UTF-16 span, including symbols such as emoji.
        let start = end - trimmed.len();
        ranges.push((start..end, finished));
    }
}

pub(crate) fn han(ch: char) -> bool {
    matches!(ch, '\u{3400}'..='\u{4dbf}' | '\u{4e00}'..='\u{9fff}' | '\u{20000}'..='\u{323af}')
}

fn kana(ch: char) -> bool {
    matches!(ch, '\u{3041}'..='\u{309f}' | '\u{30a1}'..='\u{30fa}' | '\u{ff66}'..='\u{ff9f}')
}

fn hangul(ch: char) -> bool {
    matches!(ch, '\u{1100}'..='\u{11ff}' | '\u{3130}'..='\u{318f}' | '\u{ac00}'..='\u{d7ff}')
}

fn anchored_language(tag: &str, tokens: &[Word<'_>]) -> bool {
    let markers = PACKS.iter().find(|pack| pack.tag == tag).unwrap().markers;
    let mut matches = markers
        .split_ascii_whitespace()
        .filter(|marker| tokens.iter().any(|word| word.lower == *marker));
    matches.nth(1).is_some()
}

type MarkerIndex = HashMap<&'static str, Vec<usize>>;

fn additional_scores(tokens: &[Word<'_>]) -> [i32; PACKS.len()] {
    static INDEX: OnceLock<MarkerIndex> = OnceLock::new();
    let index = INDEX.get_or_init(|| {
        let mut index: MarkerIndex = HashMap::new();
        for (language, pack) in PACKS.iter().enumerate() {
            for marker in pack.markers.split_ascii_whitespace() {
                let languages = index.entry(marker).or_default();
                if !languages.contains(&language) {
                    languages.push(language);
                }
            }
        }
        index
    });
    let mut scores = [0; PACKS.len()];
    let mut seen = HashSet::new();
    for token in tokens {
        if let Some(languages) = index.get(token.lower.as_str())
            && seen.insert(token.lower.as_str())
        {
            for &language in languages {
                scores[language] += 2;
            }
        }
    }
    // Corroborate a vocabulary marker with distinctive spelling, never a name alone.
    for (tag, letters) in [("pl", "ąęłńśźż"), ("cs", "ěůř"), ("tr", "ğıİş")] {
        if let Some(index) = PACKS.iter().position(|pack| pack.tag == tag)
            && scores[index] >= 2
            && tokens
                .iter()
                .any(|word| word.lower.contains(|ch| letters.contains(ch)))
        {
            scores[index] += 3;
        }
    }
    // Portuguese nasal endings disambiguate shared vocabulary such as “para” and “documento”.
    if let Some(portuguese) = PACKS.iter().position(|pack| pack.tag == "pt")
        && scores[portuguese] >= 4
        && tokens.iter().any(|word| {
            ["ão", "ões", "ães"]
                .iter()
                .any(|ending| word.lower.ends_with(ending))
        })
    {
        scores[portuguese] += 2;
    }
    scores
}

fn detect(text: &str) -> Option<Language> {
    use Language::*;
    let tokens = words(text);
    if tokens.iter().any(|word| {
        word.text.chars().any(|ch| {
            matches!(ch,
                '\u{0370}'..='\u{03ff}' | '\u{0530}'..='\u{08ff}' | '\u{0980}'..='\u{0eff}')
        })
    }) {
        return None;
    }
    let mut cjk = 0;
    let mut japanese = 0;
    let mut latin = 0;
    let mut korean = 0;
    let mut devanagari = 0;
    let mut cyrillic = 0;
    // A decimal in CJK prose often has no surrounding spaces, unlike an isolated token.
    for ch in text.chars() {
        cjk += u32::from(han(ch));
        japanese += u32::from(kana(ch));
        latin += u32::from(matches!(ch, 'a'..='z' | 'A'..='Z' | '\u{00c0}'..='\u{024f}'));
        korean += u32::from(hangul(ch) && ch.is_alphabetic());
        devanagari += u32::from(matches!(ch, '\u{0900}'..='\u{097f}') && ch.is_alphabetic());
        cyrillic += u32::from(matches!(ch, '\u{0400}'..='\u{052f}') && ch.is_alphabetic());
    }
    if korean > 0 {
        return (korean >= 4 && korean >= latin / 2 && japanese + devanagari + cyrillic == 0)
            .then(|| Language::from_tag("ko"))
            .flatten();
    }
    if devanagari > 0 {
        return (devanagari >= 4
            && devanagari >= latin / 2
            && cjk + japanese + cyrillic == 0
            && anchored_language("hi", &tokens))
        .then(|| Language::from_tag("hi"))
        .flatten();
    }
    if cyrillic > 0 {
        return (cyrillic >= 4
            && cyrillic >= latin / 2
            && cjk + japanese == 0
            && text.contains(['і', 'ї', 'є', 'ґ', 'І', 'Ї', 'Є', 'Ґ'])
            && anchored_language("uk", &tokens))
        .then(|| Language::from_tag("uk"))
        .flatten();
    }
    if japanese > 0 {
        return (japanese >= 2 && cjk + japanese >= latin / 2).then_some(Japanese);
    }
    if cjk > 0 {
        // Han characters alone are shared with Japanese. Require Chinese evidence.
        return (cjk >= 4
            && cjk >= latin / 2
            && !text.contains(|ch| {
                "這們學書會請為個謝與從發現處聲說話議來應該記錄時報準點無對".contains(ch)
            })
            && ("这们书会请为个谢与从发处声说话议来应该录时批准点无对没给让还再厉带俩两测经见过"
                .chars()
                .filter(|&ch| text.contains(ch))
                .count()
                >= 2
                || [
                    "我们", "你们", "他们", "已经", "因为", "所以", "很多", "为了", "可以", "的是",
                    "以后", "今天", "没有",
                ]
                .iter()
                .filter(|word| text.contains(**word))
                .count()
                    >= 2))
            .then_some(Chinese);
    }

    let mut scores = [0i32; 3];
    let mut shared_accent = false;
    for word in &tokens {
        let weights = match word.lower.as_str() {
            token if crate::punctuation::first_person_contraction(token) => [3, 0, 0],
            "the" | "we" | "you" | "our" | "your" | "was" | "were" | "is" | "are" | "they"
            | "this" | "with" | "for" | "from" | "have" | "will" | "could" | "would" | "please"
            | "and" | "that" | "what" | "which" | "when" | "teh" | "i" | "other" | "should"
            | "must" | "does" | "did" | "send" | "ready" | "before" | "cannot" | "know"
            | "advice" | "advise" | "their" | "they're" | "you're" | "doesn't" | "don't"
            | "can't" | "she" | "let's" | "meet" | "invoice" | "tomorrow" | "thanks" | "my"
            | "who" | "why" | "where" | "how" | "after" | "about" | "more" | "need" | "needs"
            | "took" | "bought" | "saw" | "can" | "won't" | "isn't" | "you'll" | "we'll"
            | "it's" | "we've" | "they've" | "you've" | "youre" | "didnt" | "didn't" | "doesnt"
            | "aren't" | "wasn't" | "weren't" | "hasn't" | "haven't" | "hadn't" | "couldn't"
            | "shouldn't" | "wouldn't" | "mustn't" | "mightn't" | "needn't" | "could've"
            | "should've" | "would've" | "might've" | "must've" => [2, 0, 0],
            "left" | "arrived" | "sent" | "received" | "finished" | "agreed" | "dont" | "lets"
            | "he" | "cant" | "am" | "an" | "been" | "here" | "there" | "later" | "then"
            | "take" | "give" | "bring" | "these" | "those" | "great" | "said" | "asked"
            | "new" | "won" | "now" | "not" | "just" | "too" | "very" | "all" | "some"
            | "again" | "wait" | "welcome" | "wrote" | "spoke" | "gone" | "went" | "ate"
            | "ran" | "came" | "gave" | "chose" | "drove" | "catch" | "starts" | "ends"
            | "begins" | "opens" | "closes" | "arrives" | "leaves" => [1, 0, 0],
            "je" | "nous" | "vous" | "ils" | "elles" | "sont" | "est" | "une" | "des" | "du"
            | "dans" | "avec" | "pour" | "sur" | "mais" | "et" | "ce" | "ces" | "cette" | "par"
            | "chez" | "pas" | "être" | "suis" | "sommes" | "êtes" | "merci" | "elle" | "puis"
            | "avons" | "avez" | "avant" | "était" | "étaient" | "été" | "aussi" | "après"
            | "c'est" | "qu'il" | "qu'elle" | "leurs" | "depuis" | "lorsque" | "selon"
            | "alors" | "pendant" | "ainsi" | "français" => [0, 2, 0],
            "yo" | "tú" | "usted" | "ustedes" | "nosotros" | "nosotras" | "tiene" | "tienen"
            | "tenemos" | "ellos" | "ellas" | "los" | "las" | "una" | "unos" | "para" | "pero"
            | "por" | "con" | "del" | "son" | "está" | "están" | "han" | "hoy" | "mañana"
            | "puede" | "puedes" | "qué" | "cómo" | "cuándo" | "dónde" | "cuál" | "quién"
            | "hubo" | "hubieron" | "cuesta" | "también" | "tambien" | "sus" | "fue" | "desde"
            | "hasta" | "había" | "después" | "años" | "según" | "aunque" | "cuando" | "muy"
            | "más" | "todo" | "donde" | "hace" => [0, 0, 2],
            "in" | "to" | "of" | "do" | "use" | "by" | "it" | "at" | "on" | "has" => [1, 0, 0],
            "le" | "les" | "il" => [0, 1, 0],
            "bonjour" => [0, 3, 0],
            "el" | "un" | "y" => [0, 0, 1],
            _ if word.lower.starts_with("l'") || word.lower.starts_with("j'") => [0, 2, 0],
            _ => [0; 3],
        };
        for (score, weight) in scores.iter_mut().zip(weights) {
            *score += weight;
        }
        scores[1] += i32::from(
            word.lower
                .contains(['à', 'ç', 'è', 'ê', 'œ', 'ù', 'ô', 'û']),
        );
        // Repeated acute accents are common in Czech and Polish too.
        // Count them once and require independent evidence of Spanish.
        shared_accent |= word.lower.contains(['í', 'ó', 'ú']);
        scores[2] += i32::from(word.lower.contains('ñ')) * 2;
    }
    scores[2] += i32::from(shared_accent);
    // Short articles alone are ambiguous in French and Italian. With Spanish
    // vocabulary they help distinguish Spanish from Portuguese cognates.
    if scores[2] >= 2 {
        for marker in ["la", "en", "que", "se"] {
            scores[2] += i32::from(tokens.iter().any(|word| word.lower == marker));
        }
    }
    if text.contains(['¿', '¡']) {
        scores[2] += 3;
    }
    // Connected pronouns and contractions can identify short English replies.
    // Require a matching English verb or predicate, even for two-word replies.
    if scores[0] < 3
        && scores[1] == 0
        && scores[2] == 0
        && tokens.windows(2).enumerate().any(|(index, pair)| {
            let (a, b) = (&pair[0], &pair[1]);
            crate::text::horizontal(&text[a.end..b.start])
                && ((a.lower == "i" && crate::punctuation::pronoun_context(&b.lower))
                    // "He" alone is ambiguous (including Spanish "he").
                    // Use an adjacent English predicate, not the previous
                    // sentence's language or an arbitrary word ending in s.
                    || (matches!(a.lower.as_str(), "he" | "she" | "it")
                        && matches!(
                            b.lower.as_str(),
                            "sings" | "dances" | "plays" | "runs" | "walks" | "speaks"
                                | "writes" | "reads" | "looks" | "sounds" | "works" | "moves"
                        ))
                    || (matches!(a.lower.as_str(), "do" | "am" | "has")
                        && crate::grammar::direct_question(text, &tokens, index))
                    || crate::context::question_contraction(text, &tokens, index)
                    || (a.lower == "great" && matches!(b.lower.as_str(), "news" | "work"))
                    || (a.start == 0
                        && matches!(a.lower.as_str(), "lets" | "let's")
                        && crate::context::invitation_verb(&b.lower))
                    || crate::context::missing_im(&a.lower, b.text)
                    || crate::context::negative_contraction(&a.lower, b.text).is_some()
                    || crate::context::negative_agreement(&a.lower, b.text).is_some()
                    || crate::context::missing_contraction(&a.lower, b.text).is_some()
                    || (a.lower == "its"
                        && matches!(b.text, "raining" | "snowing" | "been" | "not" | "a" | "an")))
        })
    {
        scores[0] = 3;
    }
    let extra = additional_scores(&tokens);
    // A lone weak marker is ambiguous across languages. Require corroboration
    // from distinct English words and no competing language evidence.
    if scores == [2, 0, 0] && extra.iter().all(|&score| score < 4) {
        let mut evidence = tokens.iter().filter(|word| {
            word.lower.len() >= 3 && word.lower.is_ascii() && crate::spelling::known(&word.lower)
        });
        if let Some(first) = evidence.next()
            && evidence.any(|other| other.lower != first.lower)
        {
            scores[0] += 1;
        }
    }
    let candidates = [
        (English, scores[0]),
        (French, scores[1]),
        (Spanish, scores[2]),
    ]
    .into_iter()
    .chain(
        extra
            .into_iter()
            .enumerate()
            .filter(|(_, score)| *score >= 4)
            .map(|(index, score)| (Additional(index), score)),
    );
    let (mut language, mut best, mut next) = (English, 0, 0);
    for (candidate, score) in candidates {
        if score > best {
            (language, best, next) = (candidate, score, best);
        } else {
            next = next.max(score);
        }
    }
    (best >= 3 && best - next >= 2).then_some(language)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn short_english_predicates_need_a_connected_subject() {
        assert!(detect("He sings.").is_some_and(|lang| lang == Language::English));
        assert!(detect("She dances.").is_some_and(|lang| lang == Language::English));
        assert!(detect("He comprado dos libros.") != Some(Language::English));
        assert!(detect("He. Sings.") != Some(Language::English));
    }

    #[test]
    fn accents_need_language_context() {
        for (sentence, tag) in [
            ("Příští týden se vrátí domů.", "cs"),
            ("Przy tej ulicy rosną drzewa.", "pl"),
            ("Bu akşam görüşürüz.", "tr"),
            ("La música llegó desde Madrid.", "es"),
            ("Han sade att vi skulle åka hem.", "sv"),
            ("The meeting with José is tomorrow.", "en"),
        ] {
            assert!(detect(sentence) == Language::from_tag(tag), "{sentence}");
        }
        assert!(detect("Lívia Dúbróv").is_none());
    }
}
