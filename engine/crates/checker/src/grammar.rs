use crate::{
    Edit,
    dialect::Dialect,
    text::{Word, horizontal, preserve_case, sentence_boundary},
};

pub fn check(text: &str, words: &[Word<'_>], dialect: Dialect, edits: &mut Vec<Edit>) {
    let mut possible_subjunctive = false;
    for (index, pair) in words.windows(2).enumerate() {
        let [first, second] = pair else {
            unreachable!()
        };
        if index == 0 || sentence_boundary(&text[words[index - 1].end..first.start]) {
            possible_subjunctive = false;
        }
        let left = first.lower.as_str();
        let right = second.lower.as_str();
        if matches!(
            left,
            "if" | "wish" | "wished" | "as" | "though" | "suppose" | "whether"
        ) {
            possible_subjunctive = true;
        }

        if !horizontal(&text[first.end..second.start]) {
            continue;
        }

        if let Some((correct, reason)) = agreement(first, second, possible_subjunctive, text)
            .map(|correct| {
                let subject = first.text;
                let reason = format!(
                    "The verb must agree with its subject. Use ‘{correct}’ with ‘{subject}’ here."
                );
                (correct, reason)
            })
            .or_else(|| noun_agreement(index, words, text))
        {
            edits.push(Edit::one(
                second.range(),
                "grammar.subject-verb-agreement",
                "grammar",
                preserve_case(second.text, correct),
                reason,
            ));
        }

        if let Some(correct) = article(left, second, dialect) {
            let sound = if correct == "a" { "consonant" } else { "vowel" };
            let word = second.text;
            edits.push(Edit::one(
                first.range(),
                "grammar.indefinite-article",
                "grammar",
                preserve_case(first.text, correct),
                format!("‘{word}’ starts with a {sound} sound, so use ‘{correct}’ before it."),
            ));
        }

        if left == right
            && matches!(
                left,
                "the" | "a" | "an" | "of" | "to" | "in" | "for" | "and" | "on" | "with"
            )
        {
            edits.push(Edit::one(
                first.start..second.end,
                "grammar.repeated-word",
                "grammar",
                first.text.to_owned(),
                "Remove the repeated function word.",
            ));
        }

        if matches!(left, "could" | "should" | "would" | "might" | "must")
            && right == "of"
            && words.get(index + 2).is_some_and(|next| {
                horizontal(&text[second.end..next.start]) && participle(&next.lower)
            })
        {
            edits.push(Edit::one(
                second.range(),
                "grammar.modal-have",
                "grammar",
                preserve_case(second.text, "have"),
                "Use ‘have’ before a past participle after this modal verb.",
            ));
        }
    }
}

fn agreement(
    subject: &Word<'_>,
    verb: &Word<'_>,
    subjunctive: bool,
    text: &str,
) -> Option<&'static str> {
    if text[..subject.start].ends_with(['\'', '"', '‘', '“']) {
        return None;
    }

    let subject = subject.lower.as_str();
    let verb = verb.lower.as_str();
    let singular = matches!(subject, "he" | "she" | "it");
    let plural = matches!(subject, "we" | "you" | "they");
    let first = subject == "i";
    let correction = match verb {
        "was" if plural => "were",
        "were" if (singular || first) && !subjunctive => "was",
        "am" | "are" if singular => "is",
        "is" | "am" if plural => "are",
        "is" | "are" if first => "am",
        "have" if singular => "has",
        "has" if plural || first => "have",
        "do" if singular => "does",
        "does" if plural || first => "do",
        _ => return None,
    };
    Some(correction)
}

fn noun_agreement(index: usize, words: &[Word<'_>], text: &str) -> Option<(&'static str, String)> {
    let noun = &words[index];
    let verb = words[index + 1].lower.as_str();
    if !matches!(verb, "is" | "are")
        || !noun.is_lowercase()
        || !matches!(
            noun.lower.as_str(),
            "changes"
                | "documents"
                | "emails"
                | "files"
                | "forms"
                | "invoices"
                | "items"
                | "messages"
                | "notes"
                | "options"
                | "pages"
                | "records"
                | "reports"
                | "requests"
                | "results"
        )
    {
        return None;
    }

    let start_of_sentence = |determiner: usize| {
        let word = &words[determiner];
        let from = determiner
            .checked_sub(1)
            .map_or(0, |prior| words[prior].end);
        let gap = &text[from..word.start];
        !gap.contains(['"', '“', '”', '\'', '‘', '’', '`', ':'])
            && (determiner == 0 || sentence_boundary(gap))
    };
    let joined = |start: usize| {
        words[start..=index]
            .windows(2)
            .all(|pair| horizontal(&text[pair[0].end..pair[1].start]))
    };

    if verb == "is"
        && let Some(start) = index.checked_sub(1)
        && matches!(words[start].lower.as_str(), "the" | "these" | "those")
        && start_of_sentence(start)
        && joined(start)
    {
        return Some((
            "are",
            format!("‘{}’ is plural, so use ‘are’ here.", noun.text),
        ));
    }
    if verb == "are"
        && let Some(start) = index.checked_sub(3)
        && words[start].lower == "the"
        && words[start + 1].is_lowercase()
        && matches!(
            words[start + 1].lower.as_str(),
            "copy" | "draft" | "list" | "record" | "set" | "summary"
        )
        && words[start + 2].lower == "of"
        && start_of_sentence(start)
        && joined(start)
    {
        let head = words[start + 1].text;
        let dependent = noun.text;
        return Some((
            "is",
            format!(
                "‘{head}’ is the singular subject here, so use ‘is’ even though ‘{dependent}’ is plural."
            ),
        ));
    }
    None
}

fn article(article: &str, next: &Word<'_>, dialect: Dialect) -> Option<&'static str> {
    if !matches!(article, "a" | "an")
        || next.text.len() < 2
        || !next.lower.is_ascii()
        || next.text.chars().skip(1).any(char::is_uppercase)
    {
        return None;
    }
    let word = next.lower.as_str();
    let silent_h = ["heir", "honest", "honor", "honour", "hour"]
        .iter()
        .any(|prefix| word.starts_with(prefix))
        || (matches!(dialect, Dialect::Neutral | Dialect::Us | Dialect::Ca)
            && matches!(word, "herb" | "herbal" | "herbs"));
    let consonant_vowel = [
        "euc",
        "eul",
        "eup",
        "euro",
        "one",
        "onc",
        "unicy",
        "unicorn",
        "uniform",
        "unif",
        "unilateral",
        "union",
        "unique",
        "unisex",
        "unison",
        "unit",
        "univ",
        "use",
        "usu",
        "uti",
        "utop",
    ]
    .iter()
    .any(|prefix| word.starts_with(prefix));
    // Unknown title-case words may be names whose pronunciation is ambiguous.
    if !next.is_lowercase() && !consonant_vowel {
        return None;
    }
    let vowel_sound = silent_h || !consonant_vowel && word.starts_with(['a', 'e', 'i', 'o', 'u']);
    let correct = if vowel_sound { "an" } else { "a" };
    (correct != article).then_some(correct)
}

fn participle(word: &str) -> bool {
    word.len() > 3 && word.ends_with("ed")
        || matches!(
            word,
            "been"
                | "begun"
                | "come"
                | "done"
                | "driven"
                | "eaten"
                | "felt"
                | "found"
                | "gone"
                | "got"
                | "had"
                | "heard"
                | "known"
                | "left"
                | "lost"
                | "made"
                | "met"
                | "paid"
                | "read"
                | "run"
                | "said"
                | "seen"
                | "sent"
                | "shown"
                | "spoken"
                | "taken"
                | "thought"
                | "told"
                | "won"
                | "written"
        )
}
