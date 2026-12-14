use crate::{
    CheckerPreferences, Edit,
    text::{Word, horizontal},
};

// Real words need evidence on one or both sides. Never infer across a skipped
// URL, quotation, code fragment, clause boundary or line break.
pub(super) fn check(
    text: &str,
    words: &[Word<'_>],
    options: &CheckerPreferences,
    edits: &mut Vec<Edit>,
) {
    let curly = text.contains('’');
    let has_question = text.contains('?');
    for (i, word) in words.iter().enumerate() {
        let prev = i
            .checked_sub(1)
            .map(|n| &words[n])
            .filter(|p| horizontal(&text[p.end..word.start]))
            .map_or("", |p| p.lower.as_str());
        let next = words
            .get(i + 1)
            .filter(|n| horizontal(&text[word.end..n.start]))
            .map_or("", |n| n.lower.as_str());
        if text[..word.start].ends_with(['"', '“', '‘'])
            || !word.is_lowercase() && word.text != crate::text::capitalize(&word.lower)
        {
            continue;
        }
        let after_next = || {
            words
                .get(i + 2)
                .filter(|after| horizontal(&text[words[i + 1].end..after.start]))
                .map_or("", |after| after.lower.as_str())
        };
        let inverted = has_question && question_contraction(text, words, i);
        let contraction = missing_contraction(&word.lower, next)
            .filter(|_| word.lower != "ive" || word.is_lowercase() || prev.is_empty())
            .or_else(|| negative_contraction(prev, word.text))
            .or_else(|| {
                if !inverted {
                    None
                } else if next == "i" && word.lower == "arent" {
                    Some("aren't")
                } else {
                    negative_contraction(next, &word.lower)
                }
            });
        let (rule, category, replacement, explanation) = match (prev, word.lower.as_str(), next) {
            _ if inverted && let Some(correct) = negative_agreement(next, &word.lower) => {
                if !options.grammar || !options.punctuation {
                    continue;
                }
                (
                    "grammar.negative-agreement",
                    "grammar",
                    correct,
                    "Match the negative verb to the question’s subject and add its apostrophe.",
                )
            }
            // Only combine agreement and punctuation for a sentence-leading
            // pronoun. A conjunction or an "if" clause can change agreement.
            _ if options.grammar
                && options.punctuation
                && let Some(correct) = negative_agreement(prev, word.text)
                && leading_subject(text, words, i) =>
            {
                (
                    "grammar.negative-agreement",
                    "grammar",
                    correct,
                    "Match the negative verb to the subject and add its apostrophe.",
                )
            }
            _ if let Some(short) = contraction => (
                "punctuation.contraction",
                "punctuation",
                short,
                "Use an apostrophe to mark the missing letters in this contraction.",
            ),
            (_, "im", _) if missing_im(&word.lower, next) => (
                "punctuation.contraction",
                "punctuation",
                "I'm",
                "Capitalize the pronoun and add the apostrophe in the short form of “I am”.",
            ),
            (
                "want" | "wants" | "wanted" | "need" | "needs" | "needed" | "hope" | "trying"
                | "going",
                "too",
                "go" | "see" | "send" | "visit" | "hear" | "make" | "find" | "join" | "know"
                | "take" | "meet" | "ask" | "finish" | "buy" | "leave" | "start" | "do",
            ) => (
                "grammar.infinitive-to",
                "grammar",
                "to",
                "Use “to” before the base form of the verb. “Too” means “also” or “excessively”.",
            ),
            ("", "your", "welcome")
                if words.get(i + 2).is_none_or(|after| {
                    !horizontal(&text[words[i + 1].end..after.start])
                        || after.lower == "to"
                            && words.get(i + 3).is_some_and(|verb| {
                                horizontal(&text[after.end..verb.start])
                                    && matches!(
                                        verb.lower.as_str(),
                                        "join"
                                            | "come"
                                            | "stay"
                                            | "ask"
                                            | "use"
                                            | "visit"
                                            | "take"
                                            | "share"
                                            | "try"
                                    )
                            })
                }) =>
            {
                (
                    "grammar.youre",
                    "grammar",
                    "you're",
                    "Use “you’re” for “you are” when welcoming someone.",
                )
            }
            ("hope" | "think" | "glad" | "if" | "that", "your", "doing")
                if matches!(after_next(), "well" | "great" | "okay" | "fine")
                    && !gerund_subject(text, &words[i..]) =>
            {
                (
                    "grammar.youre",
                    "grammar",
                    "you're",
                    "Use “you’re” for “you are” before “doing” here.",
                )
            }
            (
                "for" | "appreciate" | "share" | "send",
                "you're" | "youre",
                "reply" | "review" | "patience" | "thoughts" | "input" | "understanding",
            ) => (
                "grammar.your",
                "grammar",
                "your",
                "Use “your” to show possession before a noun.",
            ),
            (_, "your", "ready" | "invited")
                if matches!(prev, "" | "if" | "when" | "that" | "think")
                    && words.get(i + 2).is_none_or(|n| {
                        !horizontal(&text[words[i + 1].end..n.start])
                            || matches!(
                                n.lower.as_str(),
                                "to" | "for" | "now" | "by" | "today" | "tomorrow"
                            )
                    }) =>
            {
                (
                    "grammar.youre",
                    "grammar",
                    "you're",
                    "Use “you’re” for “you are”. “Your” describes something that belongs to you.",
                )
            }
            (
                _,
                "you're" | "youre",
                "invoice" | "address" | "password" | "feedback" | "account" | "email" | "report"
                | "notes" | "details" | "documents" | "help" | "support" | "time" | "service",
            ) => (
                "grammar.your",
                "grammar",
                "your",
                "Use “your” to show possession before a noun.",
            ),
            (_, "their" | "they're", "is" | "are" | "was" | "were") => (
                "grammar.there",
                "grammar",
                "there",
                "Use “there” to introduce the existence of something.",
            ),
            ("", "their", "going") if gerund_subject(text, &words[i..]) => continue,
            ("", "there" | "their", "going")
                if scheduled_trip(text, words, i)
                    || words.get(i + 2).is_some_and(|n| {
                        n.lower == "to"
                            && horizontal(&text[words[i + 1].end..n.start])
                            && words.get(i + 3).is_some_and(|verb| {
                                horizontal(&text[n.end..verb.start])
                                    && matches!(
                                        verb.lower.as_str(),
                                        "be" | "have"
                                            | "do"
                                            | "see"
                                            | "meet"
                                            | "go"
                                            | "visit"
                                            | "send"
                                            | "close"
                                            | "start"
                                            | "finish"
                                            | "leave"
                                            | "buy"
                                            | "make"
                                            | "need"
                                            | "review"
                                            | "arrive"
                                            | "call"
                                            | "join"
                                            | "use"
                                            | "take"
                                    )
                            })
                    }) =>
            {
                (
                    "grammar.theyre",
                    "grammar",
                    "they're",
                    "Use “they’re” for “they are” before “going to”.",
                )
            }
            (_, "it's", "own" | "battery" | "tail" | "lid" | "contents") => (
                "grammar.its",
                "grammar",
                "its",
                "Use “its” for possession. “It’s” means “it is” or “it has”.",
            ),
            (_, "its", "been") => (
                "grammar.it-is",
                "grammar",
                "it's",
                "Use “it’s” for “it has” before “been”.",
            ),
            (
                "" | "think" | "guess" | "if" | "that" | "because" | "know" | "hope" | "sure",
                "its",
                "a" | "an",
            ) if words[i + 1].is_lowercase() && !matches!(after_next(), "" | "la" | "priori") => (
                "grammar.it-is",
                "grammar",
                "it's",
                "Use “it’s” for “it is” before the article.",
            ),
            ("think" | "hope" | "guess" | "sure" | "if", "its", "working")
                if matches!(after_next(), "" | "now" | "again" | "well" | "properly") =>
            {
                (
                    "grammar.it-is",
                    "grammar",
                    "it's",
                    "Use “it’s” for “it is” before “working” here.",
                )
            }
            (_, "its", "raining" | "snowing" | "not")
                if next != "not"
                    || matches!(
                        after_next(),
                        "working"
                            | "going"
                            | "ready"
                            | "possible"
                            | "clear"
                            | "easy"
                            | "too"
                            | "a"
                            | "an"
                            | "the"
                    ) =>
            {
                (
                    "grammar.it-is",
                    "grammar",
                    "it's",
                    "Here the sentence needs “it is”.",
                )
            }
            (
                "please" | "to" | "can" | "could" | "should" | "will",
                "advice",
                "me" | "us" | "them",
            ) => (
                "grammar.advise",
                "grammar",
                "advise",
                "Use the verb “advise” for giving a recommendation.",
            ),
            ("my" | "your" | "our" | "his" | "her" | "their", "advise", _) => (
                "grammar.advice",
                "grammar",
                "advice",
                "Use the noun “advice” for a recommendation.",
            ),
            (
                "better" | "worse" | "more" | "less" | "faster" | "longer",
                "then",
                "the" | "we" | "i" | "you" | "they" | "expected" | "before",
            ) => (
                "grammar.comparison",
                "grammar",
                "than",
                "Use “than” to compare two things.",
            ),
            ("he" | "she" | "it", "dont", _) if options.grammar && options.punctuation => (
                "grammar.negative-agreement",
                "grammar",
                "doesn't",
                "Use “doesn’t” with a singular third-person subject.",
            ),
            ("i" | "you" | "we" | "they" | "please", "dont", _) | ("", "dont", _) => (
                "punctuation.contraction",
                "punctuation",
                "don't",
                "The apostrophe marks the missing letter in “do not”.",
            ),
            ("i" | "you" | "we" | "they" | "he" | "she" | "it", "cant", _) => (
                "punctuation.contraction",
                "punctuation",
                "can't",
                "Use an apostrophe in the short form of “cannot”.",
            ),
            ("he" | "she" | "it", "doesnt", _) => (
                "punctuation.contraction",
                "punctuation",
                "doesn't",
                "Add an apostrophe to contract “does not”.",
            ),
            ("i" | "you" | "we" | "they" | "he" | "she" | "it", "didnt", _) => (
                "punctuation.contraction",
                "punctuation",
                "didn't",
                "Add an apostrophe to contract “did not”.",
            ),
            _ if let Some(correct) = crate::grammar::past_participle(word.text, next)
                && perfect_context(text, words, i) =>
            {
                (
                    "grammar.past-participle",
                    "grammar",
                    correct,
                    "Use the past participle after this form of “have”.",
                )
            }
            (
                "please" | "can" | "can't" | "cannot" | "couldn't" | "could" | "will" | "won't"
                | "should" | "to",
                "login" | "setup" | "followup",
                _,
            ) => {
                let verb = match (word.lower.as_str(), next) {
                    ("login", "to")
                        if matches!(
                            after_next(),
                            "my" | "our" | "your" | "the" | "their" | "his" | "her"
                        ) =>
                    {
                        "log in"
                    }
                    ("setup", "a" | "an" | "your" | "my" | "the" | "our")
                        if !after_next().is_empty() =>
                    {
                        "set up"
                    }
                    ("followup", "with" | "on" | "tomorrow" | "later") => "follow up",
                    _ => continue,
                };
                (
                    "grammar.phrasal-verb",
                    "grammar",
                    verb,
                    "Write the verb as two words here.",
                )
            }
            ("there", "is", "several" | "many" | "numerous" | "multiple" | "both")
                if !text[..words[i - 1].start].ends_with(['"', '“', '‘', '\'']) =>
            {
                (
                    "grammar.existential",
                    "grammar",
                    "are",
                    "Use “there are” to introduce more than one item.",
                )
            }
            ("there", "is" | "are" | "was" | "were", _)
            | (_, "is" | "are" | "was" | "were", "there")
                if let Some(form) = crate::grammar::existential(text, words, i) =>
            {
                (
                    "grammar.existential",
                    "grammar",
                    form,
                    "Match the verb to the number of items introduced by “there”.",
                )
            }
            (
                "proposal" | "option" | "answer" | "document" | "file" | "request" | "report",
                "are",
                _,
            ) if i >= 2
                && matches!(
                    words[i - 2].lower.as_str(),
                    "neither" | "either" | "each" | "every"
                )
                && horizontal(&text[words[i - 2].end..words[i - 1].start]) =>
            {
                (
                    "grammar.singular-determiner",
                    "grammar",
                    "is",
                    "This determiner refers to a single item, so use “is”.",
                )
            }
            ("to", "see" | "meet" | "hear" | "work" | "read" | "visit" | "join" | "receive", _)
                if i >= 3
                    && (word.lower != "work"
                        || matches!(next, "with" | "for" | "on" | "together"))
                    && words[i - 2].lower == "forward"
                    && matches!(
                        words[i - 3].lower.as_str(),
                        "look" | "looking" | "looks" | "looked"
                    )
                    && horizontal(&text[words[i - 3].end..words[i - 2].start])
                    && horizontal(&text[words[i - 2].end..words[i - 1].start]) =>
            {
                (
                    "grammar.look-forward",
                    "grammar",
                    match word.lower.as_str() {
                        "see" => "seeing",
                        "meet" => "meeting",
                        "hear" => "hearing",
                        "work" => "working",
                        "read" => "reading",
                        "visit" => "visiting",
                        "join" => "joining",
                        _ => "receiving",
                    },
                    "The “to” in “look forward to” is a preposition. Follow it with an -ing form.",
                )
            }
            ("", "lets", verb) if invitation_verb(verb) => (
                "punctuation.lets",
                "punctuation",
                "let's",
                "Use “let’s” for “let us” when making a suggestion.",
            ),
            ("my" | "your" | "our" | "shared", "calender", _) | ("the", "calender", _)
                if prev != "the"
                    || i >= 2
                        && matches!(words[i - 2].lower.as_str(), "on" | "in")
                        && horizontal(&text[words[i - 2].end..words[i - 1].start]) =>
            {
                (
                    "spelling.calendar",
                    "spelling",
                    "calendar",
                    "For dates and appointments, use “calendar”. A calender is a machine.",
                )
            }
            _ => continue,
        };
        if !(match category {
            "grammar" => options.grammar,
            "punctuation" => options.punctuation,
            _ => options.spelling,
        }) || options
            .personal_words
            .iter()
            .any(|w| w.eq_ignore_ascii_case(word.text))
        {
            continue;
        }
        let mut change =
            crate::punctuation::replacement_case(text, words, i, replacement, options.punctuation);
        if curly {
            change = change.replace('\'', "’");
        }
        edits.push(Edit::one(word.range(), rule, category, change, explanation));
    }
}

pub(super) fn invitation_verb(word: &str) -> bool {
    matches!(
        word,
        "meet"
            | "go"
            | "plan"
            | "review"
            | "start"
            | "try"
            | "discuss"
            | "check"
            | "get"
            | "talk"
            | "do"
            | "catch"
    )
}

// "The chance I had went away" contains two clauses. Only treat have
// as an auxiliary after a clear subject or modal, or in a contraction.
fn perfect_context(text: &str, words: &[Word<'_>], i: usize) -> bool {
    let Some(mut aux) = i.checked_sub(1) else {
        return false;
    };
    if words[aux].lower == "ever" || crate::grammar::perfect_modifier(&words[aux].lower) {
        let Some(previous) = aux.checked_sub(1) else {
            return false;
        };
        aux = previous;
    }
    if text[..words[aux].start].ends_with(['"', '“', '‘', '\'']) {
        return false;
    }
    if !words[aux..=i]
        .windows(2)
        .all(|p| horizontal(&text[p[0].end..p[1].start]))
    {
        return false;
    }
    if aux > 0
        && matches!(
            words[aux - 1].lower.as_str(),
            "have" | "has" | "had" | "haven't" | "hasn't" | "hadn't" | "havent" | "hasnt" | "hadnt"
        )
        && crate::grammar::direct_question(text, words, aux - 1)
    {
        return true;
    }
    match words[aux].lower.as_str() {
        "i've" | "we've" | "they've" | "you've" | "haven't" | "hasn't" | "hadn't" | "should've"
        | "could've" | "would've" | "might've" | "must've" => return true,
        "have" if crate::grammar::modal_before(text, words, aux).is_some() => return true,
        token if modal_contraction(token).is_some() => return true,
        "have" | "has" | "had" | "havent" | "hasnt" | "hadnt" => (),
        _ => return false,
    }
    let Some(subject) = aux.checked_sub(1) else {
        return false;
    };
    if !horizontal(&text[words[subject].end..words[aux].start])
        || text[..words[subject].start].ends_with(['"', '“', '‘', '\''])
    {
        return false;
    }
    match words[subject].lower.as_str() {
        "will" => true,
        "team" | "friend" | "teacher" | "baby" | "manager" | "colleague" | "client" | "student"
        | "customer" | "students" | "colleagues" | "friends" => {
            subject > 0
                && matches!(
                    words[subject - 1].lower.as_str(),
                    "the" | "my" | "our" | "their" | "your" | "his" | "her"
                )
                && horizontal(&text[words[subject - 1].end..words[subject].start])
        }
        "i" | "you" | "he" | "she" | "they" | "it" | "we" => {
            subject == 0
                || !horizontal(&text[words[subject - 1].end..words[subject].start])
                || matches!(
                    words[subject - 1].lower.as_str(),
                    "and" | "but" | "if" | "when" | "that" | "because"
                )
        }
        _ => false,
    }
}

fn gerund_subject(text: &str, phrase: &[Word<'_>]) -> bool {
    phrase
        .windows(2)
        .take(9)
        .take_while(|pair| horizontal(&text[pair[0].end..pair[1].start]))
        .any(|pair| {
            matches!(
                pair[1].lower.as_str(),
                "is" | "was"
                    | "has"
                    | "had"
                    | "will"
                    | "would"
                    | "could"
                    | "seems"
                    | "meant"
                    | "caused"
                    | "made"
                    | "surprised"
                    | "upset"
                    | "matters"
            )
        })
}

// A possessive gerund can be a subject ("Their going to the park was a
// surprise"). Only infer a trip when a time expression closes the sentence.
fn scheduled_trip(text: &str, words: &[Word<'_>], i: usize) -> bool {
    let Some(phrase) = words.get(i..i + 6) else {
        return false;
    };
    (i == 0 || crate::text::sentence_boundary(&text[words[i - 1].end..phrase[0].start]))
        && phrase[2].lower == "to"
        && phrase[3].lower == "the"
        && matches!(
            phrase[4].lower.as_str(),
            "park"
                | "office"
                | "airport"
                | "beach"
                | "station"
                | "store"
                | "hospital"
                | "library"
                | "market"
                | "gym"
                | "meeting"
                | "conference"
        )
        && matches!(
            phrase[5].lower.as_str(),
            "today" | "tomorrow" | "tonight" | "now"
        )
        && text[phrase[5].end..].starts_with(['.', '!'])
        && phrase
            .windows(2)
            .all(|p| horizontal(&text[p[0].end..p[1].start]))
}

fn leading_subject(text: &str, words: &[Word<'_>], verb: usize) -> bool {
    let Some(index) = verb.checked_sub(1) else {
        return false;
    };
    let start = words[index].start;
    let before = if index == 0 { 0 } else { words[index - 1].end };
    let gap = text[before..start].trim_end_matches([' ', '\t']);
    (index == 0 && gap.is_empty()) || gap.ends_with(['.', '?', '!', '\n', '\r'])
}

pub(super) fn question_contraction(text: &str, words: &[Word<'_>], index: usize) -> bool {
    matches!(
        words[index].lower.as_str(),
        "dont" | "doesnt" | "hasnt" | "havent" | "isnt" | "arent" | "wasnt" | "werent"
    ) && crate::grammar::direct_question(text, words, index)
}

pub(super) fn negative_agreement(subject: &str, word: &str) -> Option<&'static str> {
    match (subject, word) {
        ("we" | "you" | "they", "isnt") => Some("aren't"),
        ("he" | "she" | "it", "arent") => Some("isn't"),
        ("we" | "you" | "they", "wasnt") => Some("weren't"),
        ("he" | "she" | "it" | "i", "werent") => Some("wasn't"),
        ("we" | "you" | "they" | "i", "hasnt") => Some("haven't"),
        ("he" | "she" | "it", "havent") => Some("hasn't"),
        ("we" | "you" | "they" | "i", "doesnt") => Some("don't"),
        ("he" | "she" | "it", "dont") => Some("doesn't"),
        _ => None,
    }
}

// Require a directly connected subject. "Wont" is a valid noun in
// "as is her wont", and an isolated fragment can be a name or identifier.
pub(super) fn negative_contraction(subject: &str, word: &str) -> Option<&'static str> {
    let singular = matches!(subject, "he" | "she" | "it");
    let plural = matches!(subject, "we" | "you" | "they");
    if !(singular || plural || subject == "i") {
        return None;
    }
    Some(match word {
        "isnt" if singular => "isn't",
        "dont" if plural || subject == "i" => "don't",
        "arent" if plural => "aren't",
        "wasnt" if singular || subject == "i" => "wasn't",
        "werent" if plural => "weren't",
        "hasnt" if singular => "hasn't",
        "havent" if plural || subject == "i" => "haven't",
        "hadnt" => "hadn't",
        "wont" => "won't",
        "couldnt" => "couldn't",
        "shouldnt" => "shouldn't",
        "wouldnt" => "wouldn't",
        "mustnt" => "mustn't",
        "mightnt" => "mightn't",
        "neednt" => "needn't",
        _ => return None,
    })
}

pub(super) fn modal_contraction(word: &str) -> Option<&'static str> {
    Some(match word {
        "couldve" => "could've",
        "shouldve" => "should've",
        "wouldve" => "would've",
        "mightve" => "might've",
        "mustve" => "must've",
        _ => return None,
    })
}

// Require a connected English predicate. "Cant" can be a noun and "Ive" a surname.
pub(super) fn missing_contraction(word: &str, next: &str) -> Option<&'static str> {
    if let Some(short) = modal_contraction(word)
        && (crate::grammar::participle(next)
            || crate::grammar::past_participle(next, "").is_some()
            || crate::grammar::perfect_modifier(next)
            || next == "saw")
    {
        return Some(short);
    }
    match (word, next) {
        (
            "ive" | "weve" | "theyve" | "youve",
            "attached" | "already" | "just" | "been" | "sent" | "received" | "seen" | "heard"
            | "got" | "finished" | "never" | "added" | "updated",
        ) => Some(match word {
            "ive" => "I've",
            "weve" => "we've",
            "theyve" => "they've",
            _ => "you've",
        }),
        (
            "youre" | "theyre",
            "welcome" | "invited" | "ready" | "going" | "doing" | "on" | "in" | "not" | "right"
            | "here" | "looking" | "working" | "late",
        ) => Some(if word == "youre" { "you're" } else { "they're" }),
        ("cant", "wait" | "believe" | "find" | "see" | "open" | "remember") => Some("can't"),
        ("doesnt", "he" | "she" | "it") => Some("doesn't"),
        ("didnt", "i" | "you" | "he" | "she" | "it" | "we" | "they") => Some("didn't"),
        ("hows", "it" | "your" | "the" | "everything") => Some("how's"),
        _ => None,
    }
}

// "im" is also a German preposition. Limit this to common English predicates.
pub(super) fn missing_im(word: &str, next: &str) -> bool {
    word == "im"
        && matches!(
            next,
            "happy"
                | "fine"
                | "ready"
                | "not"
                | "going"
                | "waiting"
                | "looking"
                | "sorry"
                | "glad"
                | "sure"
                | "working"
                | "trying"
                | "tired"
                | "excited"
                | "late"
        )
}
