use crate::{
    Edit,
    dialect::Dialect,
    text::{Word, horizontal, preserve_case, sentence_boundary},
};

// The same auxiliary governs the base form in "she won't go" and
// "won't she go?". A missing apostrophe can be fixed independently.
fn negative_auxiliary(word: &str) -> bool {
    matches!(
        word,
        "didn't"
            | "didnt"
            | "doesn't"
            | "doesnt"
            | "don't"
            | "dont"
            | "can't"
            | "cant"
            | "couldn't"
            | "couldnt"
            | "wouldn't"
            | "wouldnt"
            | "won't"
            | "wont"
            | "shouldn't"
            | "shouldnt"
            | "mustn't"
            | "mustnt"
            | "mightn't"
            | "mightnt"
            | "needn't"
            | "neednt"
    )
}

pub fn check(
    text: &str,
    words: &[Word<'_>],
    dialect: Dialect,
    punctuation: bool,
    edits: &mut Vec<Edit>,
) {
    let mut possible_subjunctive = false;
    let has_question = text.contains('?');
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

        let prior = index
            .checked_sub(1)
            .map(|n| &words[n])
            .filter(|prior| horizontal(&text[prior.end..first.start]));
        if matches!(left, "a" | "an")
            && matches!(right, "some" | "few")
            && let Some(edit) = quantity(text, words, index, dialect, punctuation)
        {
            edits.push(edit);
        }
        if second.text == "to"
            && let Some(ongoing) = pronoun_clause(text, words, index)
        {
            if ongoing && let Some(edit) = progressive(first) {
                edits.push(edit);
            }
            // Limit this to infinitive complements. In "look forward to" or
            // "be used to", the same word introduces a noun or a gerund.
            if matches!(
                first.text,
                "want"
                    | "wants"
                    | "wanted"
                    | "need"
                    | "needs"
                    | "needed"
                    | "try"
                    | "tries"
                    | "tried"
                    | "trying"
                    | "able"
                    | "unable"
                    | "decided"
                    | "plan"
                    | "plans"
                    | "planning"
                    | "hope"
                    | "hoping"
                    | "expect"
            ) {
                check_base_verb(text, second, second.end, &words[index + 2..], edits);
            }
        }
        // Inverted questions and coordinated subjects do not follow the usual
        // pronoun + finite verb pattern. "Did she have" and "you and he have"
        // must not become "she has" and "he has".
        let mandative = prior.is_some_and(|p| {
            let trigger = if p.lower == "that"
                && index >= 2
                && horizontal(&text[words[index - 2].end..p.start])
            {
                &words[index - 2]
            } else {
                p
            };
            matches!(
                trigger.lower.as_str(),
                "suggest"
                    | "suggests"
                    | "suggested"
                    | "recommend"
                    | "recommends"
                    | "recommended"
                    | "insist"
                    | "insists"
                    | "insisted"
                    | "require"
                    | "requires"
                    | "required"
                    | "demand"
                    | "demands"
                    | "demanded"
                    | "propose"
                    | "proposed"
                    | "essential"
                    | "important"
                    | "necessary"
                    | "crucial"
                    | "vital"
                    | "imperative"
            )
        });
        let dependent = mandative
            || prior.is_some_and(|p| negative_auxiliary(&p.lower))
            || prior.is_some_and(|p| {
                matches!(
                    p.lower.as_str(),
                    "and"
                        | "or"
                        | "nor"
                        | "did"
                        | "do"
                        | "does"
                        | "can"
                        | "could"
                        | "will"
                        | "would"
                        | "shall"
                        | "should"
                        | "may"
                        | "might"
                        | "must"
                        | "let"
                )
            });
        let direct = index == 0 || sentence_boundary(&text[words[index - 1].end..first.start]);
        if let Some((correct, reason)) = (!dependent)
            .then(|| agreement(first, second, possible_subjunctive, text, direct))
            .flatten()
            .map(|correct| {
                let subject = first.text;
                let reason = format!(
                    "The verb must agree with its subject. Use ‘{correct}’ with ‘{subject}’ here."
                );
                (correct, reason)
            })
            .or_else(|| singular_agreement(index, words, text))
        {
            edits.push(Edit::one(
                second.range(),
                "grammar.subject-verb-agreement",
                "grammar",
                preserve_case(second.text, correct),
                reason,
            ));
        } else if let Some(edit) = noun_agreement(index, words, text) {
            edits.push(edit);
        }

        if matches!(left, "he" | "she" | "it" | "we" | "i" | "they" | "you")
            && !text[..first.start].ends_with(['"', '“', '\'', '\x60'])
            // In "what I did went wrong", did ends the preceding clause.
            && (!matches!(right, "did" | "does") || direct || prior.is_none_or(|p|
                matches!(p.lower.as_str(), "and" | "but" | "because" | "when" | "if" | "then" | "so")))
            && (negative_auxiliary(right)
                || matches!(
                    right,
                    "did" | "does" | "can" | "could" | "would" | "will" | "should" | "must" | "might"
                ))
        {
            check_base_verb(text, second, second.end, &words[index + 2..], edits);
        }

        let embedded = embedded_question(text, words, index);
        let inverted = embedded.is_some();
        let question = has_question
            && !inverted
            && matches!(
                left,
                "do" | "does"
                    | "did"
                    | "don't"
                    | "doesn't"
                    | "didn't"
                    | "am"
                    | "is"
                    | "are"
                    | "was"
                    | "were"
                    | "isn't"
                    | "aren't"
                    | "wasn't"
                    | "weren't"
                    | "has"
                    | "have"
                    | "hasn't"
                    | "haven't"
            )
            && direct_question(text, words, index);
        if question && let Some(correct) = agreement(second, first, false, text, false) {
            edits.push(Edit::one(
                first.range(),
                "grammar.subject-verb-agreement",
                "grammar",
                crate::punctuation::replacement_case(text, words, index, correct, punctuation),
                format!("Use ‘{correct}’ before ‘{}’ in this question.", second.text),
            ));
        }
        if let Some(edit) = embedded {
            let includes_main_verb = edit.range.end > second.end;
            edits.push(edit);
            if includes_main_verb {
                continue;
            }
        }

        // Only treat a short, unmodified event noun as the subject.
        // A participle after a noun can instead be a modifier ("the meeting
        // scheduled for Monday"), so limit this path to event predicates.
        if has_question
            && matches!(left, "does" | "did" | "doesn't" | "didn't")
            && matches!(right, "the" | "our" | "your" | "this")
            && let [event, verb, rest @ ..] = &words[index + 2..]
            && matches!(
                event.text,
                "meeting"
                    | "call"
                    | "class"
                    | "session"
                    | "workshop"
                    | "event"
                    | "conference"
                    | "show"
                    | "course"
            )
            && matches!(
                verb.text,
                "starts" | "finishes" | "begins" | "began" | "ends"
            )
            && horizontal(&text[second.end..event.start])
            && starts_question(text, words, index)
            && ends_question(text, verb.end, rest)
        {
            check_base_verb(text, first, event.end, &words[index + 3..], edits);
        }

        // A reordered modal may still need a separate base verb correction.
        if (negative_auxiliary(left)
            || matches!(
                left,
                "did"
                    | "does"
                    | "do"
                    | "can"
                    | "could"
                    | "will"
                    | "would"
                    | "should"
                    | "must"
                    | "might"
            ))
            && matches!(right, "he" | "she" | "it" | "we" | "i" | "they" | "you")
            && (question
                || inverted
                || direct
                || prior.is_some_and(|p| {
                    matches!(
                        p.lower.as_str(),
                        "what" | "when" | "where" | "why" | "who" | "how" | "which"
                    )
                }))
            && !text[..first.start].ends_with(['"', '“', '\'', '\x60'])
        {
            check_base_verb(text, first, second.end, &words[index + 2..], edits);
        }

        if left != right
            && !prior.is_some_and(|word| word.lower == left)
            && let Some(correct) = article(left, second, dialect)
        {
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
            && !prior.is_some_and(|word| word.lower == left)
            && matches!(
                left,
                "the" | "a" | "an" | "of" | "to" | "in" | "for" | "and" | "on" | "with"
            )
        {
            // Emit one non-overlapping edit, including any article change
            // required by the word after the run.
            let mut end = second.end;
            let mut correction = None;
            for next in &words[index + 2..] {
                if !horizontal(&text[end..next.start]) {
                    break;
                }
                if next.lower != left {
                    correction = article(left, next, dialect);
                    break;
                }
                end = next.end;
            }
            edits.push(Edit::one(
                first.start..end,
                "grammar.repeated-word",
                "grammar",
                correction.map_or_else(
                    || first.text.to_owned(),
                    |word| preserve_case(first.text, word),
                ),
                if correction.is_some() {
                    "Remove the repetition and match the article to the following sound."
                } else {
                    "Remove the repeated function word."
                },
            ));
        }

        if right == "of"
            && let Some(edit) = modal_have(text, words, index + 1)
        {
            edits.push(edit);
        }
    }
}

pub(super) fn modal_before(text: &str, words: &[Word<'_>], index: usize) -> Option<usize> {
    let mut m = index.checked_sub(1)?;
    if words[m].lower == "not" {
        m = m.checked_sub(1)?;
    }
    (matches!(
        words[m].lower.as_str(),
        "could"
            | "should"
            | "would"
            | "might"
            | "must"
            | "couldn't"
            | "shouldn't"
            | "wouldn't"
            | "mightn't"
            | "mustn't"
            | "couldnt"
            | "shouldnt"
            | "wouldnt"
            | "mightnt"
            | "mustnt"
    ) && words[m..=index]
        .windows(2)
        .all(|p| horizontal(&text[p[0].end..p[1].start])))
    .then_some(m)
}

pub(super) fn perfect_modifier(word: &str) -> bool {
    matches!(
        word,
        "not" | "never" | "already" | "just" | "easily" | "probably" | "also"
    )
}

fn modal_have(text: &str, words: &[Word<'_>], index: usize) -> Option<Edit> {
    let modal = modal_before(text, words, index)?;
    let of = &words[index];
    let mut verb = index + 1;
    if perfect_modifier(&words.get(verb)?.lower) {
        verb += 1;
    }
    let main = words.get(verb)?;
    if !words[index..=verb]
        .windows(2)
        .all(|p| horizontal(&text[p[0].end..p[1].start]))
    {
        return None;
    }
    // In "we saved what we could of damaged goods", "of" starts a new phrase.
    if modal >= 2
        && matches!(
            words[modal - 2].lower.as_str(),
            "what" | "all" | "as" | "everything"
        )
        && words[modal - 2..=modal]
            .windows(2)
            .all(|p| horizontal(&text[p[0].end..p[1].start]))
        && main.lower.ends_with("ed")
    {
        return None;
    }
    let following = words
        .get(verb + 1)
        .filter(|w| horizontal(&text[main.end..w.start]))
        .map_or("", |w| w.lower.as_str());
    let have = preserve_case(of.text, "have");
    let (range, replacement) = if let Some(form) = past_participle(main.text, following) {
        (
            of.start..main.end,
            format!("{have}{}{form}", &text[of.end..main.start]),
        )
    } else if participle(&main.lower) {
        (of.range(), have)
    } else {
        return None;
    };
    Some(Edit::one(
        range,
        "grammar.modal-have",
        "grammar",
        replacement,
        "Use “have” and a past participle after this modal verb.",
    ))
}

fn agreement(
    subject: &Word<'_>,
    verb: &Word<'_>,
    subjunctive: bool,
    text: &str,
    direct: bool,
) -> Option<&'static str> {
    if text[..subject.start].ends_with(['\'', '"', '‘', '“']) {
        return None;
    }

    let subject = subject.lower.as_str();
    let contracted = |straight, curly| {
        if verb.text.contains('’') {
            curly
        } else {
            straight
        }
    };
    let verb = verb.lower.as_str();
    // Match negative auxiliaries without changing an apostrophe’s style.
    let singular = matches!(subject, "he" | "she" | "it");
    let plural = matches!(subject, "we" | "you" | "they");
    let first = subject == "i";
    let correction = match verb {
        "isn't" if plural => contracted("aren't", "aren’t"),
        "aren't" if singular => contracted("isn't", "isn’t"),
        "wasn't" if plural => contracted("weren't", "weren’t"),
        "weren't" if (singular || first) && !subjunctive => contracted("wasn't", "wasn’t"),
        "don't" if singular => contracted("doesn't", "doesn’t"),
        "doesn't" if plural || first => contracted("don't", "don’t"),
        "hasn't" if plural || first => contracted("haven't", "haven’t"),
        "haven't" if singular => contracted("hasn't", "hasn’t"),
        "was" if plural => "were",
        "were" if (singular || first) && !subjunctive => "was",
        "am" | "are" if singular => "is",
        "is" | "am" if plural => "are",
        "is" | "are" if first => "am",
        "have" if singular => "has",
        "has" if plural || first => "have",
        "do" if singular => "does",
        "does" if plural || first => "do",
        "go" if singular && direct => "goes",
        "need" if singular && direct => "needs",
        "want" if singular && direct => "wants",
        "goes" if plural || first => "go",
        "needs" if plural || first => "need",
        "wants" if plural || first => "want",
        _ => return None,
    };
    Some(correction)
}

fn coordinated(text: &str, subject: &Word<'_>, next: Option<&Word<'_>>) -> bool {
    next.is_some_and(|word| {
        matches!(word.lower.as_str(), "and" | "or" | "nor")
            && horizontal(&text[subject.end..word.start])
    })
}

// Require a short question and a single pronoun subject. A conditional
// ("Were I to accept, ...") also puts the verb first.
pub(super) fn direct_question(text: &str, words: &[Word<'_>], index: usize) -> bool {
    let [aux, subject, rest @ ..] = &words[index..] else {
        return false;
    };
    if !matches!(
        subject.text,
        "I" | "we" | "you" | "he" | "she" | "it" | "they"
    ) || !horizontal(&text[aux.end..subject.start])
        || coordinated(text, subject, rest.first())
        || aux.lower == "were" && rest.first().is_some_and(|n| matches!(n.text, "to" | "not"))
    {
        return false;
    }
    if !starts_question(text, words, index) {
        return false;
    }
    // "Do it now?" and "Have it ready?" can be requests.
    if subject.text == "it"
        && (aux.lower == "have"
            || matches!(aux.lower.as_str(), "do" | "don't" | "dont")
                && !rest.first().is_some_and(|n| {
                    matches!(n.text, "work" | "cost" | "need" | "mean" | "seem" | "take")
                }))
    {
        return false;
    }
    ends_question(text, subject.end, rest)
}

fn starts_question(text: &str, words: &[Word<'_>], index: usize) -> bool {
    let aux = &words[index];
    let mut start = index;
    if index > 0 && horizontal(&text[words[index - 1].end..aux.start]) {
        let prior = &words[index - 1];
        start = match prior.lower.as_str() {
            "why" | "when" | "where" | "how" | "what" | "who" | "which" => index - 1,
            "often" | "long" | "much" | "far" | "soon" | "old" | "late" | "early" | "time"
                if index >= 2
                    && words[index - 2].lower
                        == if prior.lower == "time" { "what" } else { "how" }
                    && horizontal(&text[words[index - 2].end..prior.start]) =>
            {
                index - 2
            }
            _ => return false,
        };
    }
    let before = if start == 0 { 0 } else { words[start - 1].end };
    let gap = text[before..words[start].start].trim_end_matches([' ', '\t']);
    gap.ends_with(['.', '?', '!', '\n', '\r'])
        || start == 0 && !gap.contains(['"', '“', '‘', '\'', '`', '/', '@'])
}

fn ends_question(text: &str, mut end: usize, rest: &[Word<'_>]) -> bool {
    for next in rest.iter().take(24) {
        if !horizontal(&text[end..next.start]) {
            break;
        }
        end = next.end;
    }
    text[end..].starts_with('?')
}

// In an embedded question the subject precedes the auxiliary. Keep pronouns
// and tense intact and never infer a verb form from an unknown word.
fn embedded_question(text: &str, words: &[Word<'_>], index: usize) -> Option<Edit> {
    let auxiliary = &words[index];
    let subject = &words[index + 1];
    if index < 2
        || !matches!(
            subject.text,
            "you" | "he" | "she" | "it" | "they" | "we" | "I"
        )
        || coordinated(text, subject, words.get(index + 2))
    {
        return None;
    }
    let mut trigger = match (words[index - 2].text, words[index - 1].text) {
        (_, "when" | "what" | "where" | "why" | "how" | "who" | "whether") => index - 2,
        ("what", "time")
        | ("how", "much" | "long" | "far" | "often" | "soon" | "old" | "late" | "early") => {
            index.checked_sub(3)?
        }
        _ => return None,
    };
    let object = matches!(
        words[trigger].lower.as_str(),
        "me" | "us" | "him" | "her" | "them" | "you"
    );
    if object {
        trigger = trigger.checked_sub(1)?;
    }
    let reporting = words[trigger].lower.as_str();
    if !(matches!(
        reporting,
        "ask" | "asked" | "asks" | "asking" | "tell" | "told"
    ) || !object
        && matches!(
            reporting,
            "know"
                | "knows"
                | "knew"
                | "wonder"
                | "wondering"
                | "wondered"
                | "explain"
                | "understand"
        ))
        || !words[trigger..=index + 1]
            .windows(2)
            .all(|pair| horizontal(&text[pair[0].end..pair[1].start]))
    {
        return None;
    }
    let singular = matches!(subject.text, "she" | "he" | "it");
    let mut end = subject.end;
    let verb = match auxiliary.text {
        "am" | "are" | "is" | "was" | "were" | "has" | "have" => {
            agreement(subject, auxiliary, false, text, false).unwrap_or(auxiliary.text)
        }
        "had" | "can" | "could" | "will" | "would" | "should" | "might" | "must" => auxiliary.text,
        "do" | "does" | "did" => {
            let main = words.get(index + 2)?;
            if !horizontal(&text[subject.end..main.start]) {
                return None;
            }
            // Resolve a doubled past tense ("where did she went") in this edit
            // so a second pass is not needed to fix the word order.
            let &(base, past, third) = EMBEDDED_VERBS.iter().find(|&&(base, past, third)| {
                main.text == base || main.text == if auxiliary.text == "did" { past } else { third }
            })?;
            end = main.end;
            match auxiliary.text {
                "did" => past,
                _ if singular => third,
                _ => base,
            }
        }
        _ => return None,
    };
    Some(Edit::one(
        auxiliary.start..end,
        "grammar.embedded-question",
        "grammar",
        format!("{} {verb}", subject.text),
        "In an indirect question, put the subject before the verb.",
    ))
}

const EMBEDDED_VERBS: &[(&str, &str, &str)] = &[
    ("arrive", "arrived", "arrives"),
    ("begin", "began", "begins"),
    ("bring", "brought", "brings"),
    ("buy", "bought", "buys"),
    ("call", "called", "calls"),
    ("come", "came", "comes"),
    ("cost", "cost", "costs"),
    ("do", "did", "does"),
    ("end", "ended", "ends"),
    ("find", "found", "finds"),
    ("finish", "finished", "finishes"),
    ("get", "got", "gets"),
    ("go", "went", "goes"),
    ("have", "had", "has"),
    ("leave", "left", "leaves"),
    ("like", "liked", "likes"),
    ("live", "lived", "lives"),
    ("make", "made", "makes"),
    ("mean", "meant", "means"),
    ("meet", "met", "meets"),
    ("need", "needed", "needs"),
    ("pay", "paid", "pays"),
    ("read", "read", "reads"),
    ("say", "said", "says"),
    ("see", "saw", "sees"),
    ("send", "sent", "sends"),
    ("start", "started", "starts"),
    ("take", "took", "takes"),
    ("tell", "told", "tells"),
    ("think", "thought", "thinks"),
    ("want", "wanted", "wants"),
    ("work", "worked", "works"),
    ("write", "wrote", "writes"),
];

fn check_base_verb(
    text: &str,
    auxiliary: &Word<'_>,
    after: usize,
    phrase: &[Word<'_>],
    edits: &mut Vec<Edit>,
) {
    let Some((mut verb, mut following)) = phrase.split_first() else {
        return;
    };
    if !horizontal(&text[after..verb.start]) {
        return;
    }
    if verb.lower == "not"
        || auxiliary.end != after && matches!(verb.text, "ever" | "really" | "just" | "actually")
    {
        let Some((next, rest)) = following.split_first() else {
            return;
        };
        if !horizontal(&text[verb.end..next.start]) {
            return;
        }
        verb = next;
        following = rest;
    }
    if text[verb.end..].starts_with(['-', '‑']) {
        return;
    }
    // "We did visits" and "we did fixed costs" have plural objects.
    let possible_object = auxiliary.end == after
        && matches!(auxiliary.lower.as_str(), "did" | "does")
        && phrase[0].lower != "not";
    if possible_object
        && (matches!(
            verb.text,
            "visits" | "starts" | "works" | "likes" | "finishes" | "takes"
        ) || verb.text.ends_with("ed")
            && following.first().is_some_and(|next| {
                horizontal(&text[verb.end..next.start])
                    && next.text.ends_with('s')
                    && !matches!(next.text, "this" | "his" | "us" | "its")
            }))
    {
        return;
    }
    let base = match verb.text {
        "went" | "goes" => "go",
        "spoke" | "speaks" => "speak",
        "wrote" | "writes" => "write",
        "knew" | "knows" => "know",
        "came" | "comes" => "come",
        "bought" | "buys" => "buy",
        "gave" | "gives" => "give",
        "took" | "takes" => "take",
        "ate" | "eats" => "eat",
        "sent" | "sends" => "send",
        "brought" | "brings" => "bring",
        "forgot" | "forgets" => "forget",
        "chose" | "chooses" => "choose",
        "understood" | "understands" => "understand",
        "received" | "receives" => "receive",
        "liked" | "likes" => "like",
        "called" => "call",
        "replied" => "reply",
        "worked" => "work",
        "built" => "build",
        "fixed" => "fix",
        "verified" => "verify",
        "opened" => "open",
        "closed" => "close",
        "installed" => "install",
        "updated" => "update",
        "corrected" => "correct",
        "submitted" => "submit",
        "saved" => "save",
        "created" => "create",
        "wanted" | "wants" => "want",
        "needed" | "needs" => "need",
        "asked" | "asks" => "ask",
        "arrived" | "arrives" => "arrive",
        "finished" | "finishes" => "finish",
        "checked" => "check",
        "helped" | "helps" => "help",
        "emailed" => "email",
        "missed" | "misses" => "miss",
        "changed" => "change",
        "started" | "starts" => "start",
        "tried" | "tries" => "try",
        "played" => "play",
        "visited" | "visits" => "visit",
        "watched" => "watch",
        "enjoyed" | "enjoys" => "enjoy",
        "works" => "work",
        "met" => "meet",
        "ran" => "run",
        "drove" => "drive",
        "has" => "have",
        // "Found a company" and "saw wood" use valid base verbs. Require
        // evidence of a person as the object before changing "saw".
        "found" => return,
        "saw" if auxiliary.end != after => {
            let Some(object) = following.first() else {
                return;
            };
            if !horizontal(&text[verb.end..object.start])
                || !matches!(object.text, "me" | "you" | "him" | "her" | "us" | "them")
            {
                return;
            }
            "see"
        }
        "left"
            if text[verb.end..].starts_with('-')
                || following.first().is_some_and(|word| word.lower == "click") =>
        {
            return;
        }
        form if auxiliary.end != after => {
            let Some(&(base, _, _)) = EMBEDDED_VERBS
                .iter()
                .find(|&&(base, past, third)| form != base && (form == third || form == past))
            else {
                return;
            };
            base
        }
        _ => return,
    };
    edits.push(Edit::one(
        verb.range(),
        "grammar.base-verb",
        "grammar",
        base.to_owned(),
        format!("Use the base form “{base}” after “{}”.", auxiliary.text),
    ));
}

fn singular_agreement(
    index: usize,
    words: &[Word<'_>],
    text: &str,
) -> Option<(&'static str, String)> {
    let noun = &words[index];
    if !matches!(
        noun.text,
        "friend"
            | "colleague"
            | "teacher"
            | "manager"
            | "neighbor"
            | "neighbour"
            | "brother"
            | "sister"
            | "customer"
            | "client"
            | "student"
            | "doctor"
    ) {
        return None;
    }
    let det = &words[index.checked_sub(1)?];
    if !matches!(
        det.lower.as_str(),
        "my" | "our" | "your" | "their" | "his" | "her" | "the" | "this" | "that"
    ) || !horizontal(&text[det.end..noun.start])
        || index > 1 && !sentence_boundary(&text[words[index - 2].end..det.start])
        || text[..det.start].ends_with(['"', '“', '\'', '\x60'])
    {
        return None;
    }
    let correct = match words[index + 1].text {
        "have" => "has",
        "are" => "is",
        "were" => "was",
        "need" => "needs",
        "want" => "wants",
        _ => return None,
    };
    Some((
        correct,
        format!("“{}” is singular. Use “{correct}” here.", noun.text),
    ))
}

fn progressive(verb: &Word<'_>) -> Option<Edit> {
    let form = match verb.text {
        "try" => "trying",
        "hope" => "hoping",
        "plan" => "planning",
        "wait" => "waiting",
        _ => return None,
    };
    Some(Edit::one(
        verb.range(),
        "grammar.progressive",
        "grammar",
        form.to_owned(),
        format!("Use the -ing form ‘{form}’ for an action in progress."),
    ))
}

// Restrict infinitive corrections to clear subjects. Report whether a form
// of "be" is present, distinguishing "I try to" from "I am trying to".
fn pronoun_clause(text: &str, words: &[Word<'_>], index: usize) -> Option<bool> {
    let mut aux = index.checked_sub(1)?;
    if matches!(
        words[aux].text,
        "also" | "still" | "just" | "not" | "really" | "currently"
    ) {
        aux = aux.checked_sub(1)?;
    }
    let (start, ongoing) = match words[aux].lower.as_str() {
        "i" | "he" | "she" | "it" | "we" | "you" | "they" => (aux, false),
        "i'm" | "we're" | "they're" | "you're" | "he's" | "she's" | "it's" => (aux, true),
        "am" | "is" | "are" | "was" | "were" => {
            let subject = aux.checked_sub(1)?;
            if !matches!(
                words[subject].lower.as_str(),
                "i" | "he" | "she" | "it" | "we" | "you" | "they"
            ) {
                return None;
            }
            (subject, true)
        }
        _ => return None,
    };
    if !joined(text, &words[start..=index]) || !sentence_start(text, words, start) {
        return None;
    }
    Some(ongoing)
}

fn count_noun(word: &str) -> bool {
    matches!(
        word,
        "app"
            | "application"
            | "button"
            | "change"
            | "correction"
            | "document"
            | "error"
            | "feature"
            | "field"
            | "file"
            | "issue"
            | "link"
            | "message"
            | "mistake"
            | "option"
            | "page"
            | "paragraph"
            | "popup"
            | "problem"
            | "report"
            | "request"
            | "sentence"
            | "setting"
            | "suggestion"
            | "task"
            | "test"
            | "tool"
            | "update"
            | "window"
            | "word"
    )
}

fn plural_count_noun(word: &str) -> bool {
    word.strip_suffix('s').is_some_and(count_noun)
        || matches!(
            word,
            "emails"
                | "forms"
                | "invoices"
                | "items"
                | "notes"
                | "records"
                | "results"
                | "books"
                | "tickets"
                | "meetings"
                | "examples"
                | "students"
                | "answers"
                | "proposals"
                | "projects"
                | "friends"
                | "shelves"
                | "receipts"
                | "colleagues"
                | "tables"
                | "folders"
                | "customers"
        )
}

fn sentence_start(text: &str, words: &[Word<'_>], index: usize) -> bool {
    let from = index.checked_sub(1).map_or(0, |prior| words[prior].end);
    let gap = &text[from..words[index].start];
    !gap.contains(['"', '“', '”', '\'', '‘', '’', '`', ':'])
        && (index == 0 || sentence_boundary(gap))
}

fn joined(text: &str, words: &[Word<'_>]) -> bool {
    words
        .windows(2)
        .all(|pair| horizontal(&text[pair[0].end..pair[1].start]))
}

// Do not pluralize a modifier in "a few problem reports" or infer a
// singular subject from the first item in "a file and a folder".
fn ends_noun_phrase(text: &str, words: &[Word<'_>], index: usize) -> bool {
    let rest = &text[words[index].end..];
    if rest.is_empty() || rest.starts_with(['.', '!', '?', ';', '\r', '\n']) || horizontal(rest) {
        return true;
    }
    words.get(index + 1).is_some_and(|next| {
        horizontal(&text[words[index].end..next.start])
            && matches!(
                next.text,
                "with"
                    | "in"
                    | "on"
                    | "at"
                    | "for"
                    | "to"
                    | "from"
                    | "after"
                    | "before"
                    | "during"
                    | "when"
                    | "that"
                    | "here"
                    | "there"
                    | "left"
                    | "remaining"
            )
    })
}

pub(super) fn existential(text: &str, words: &[Word<'_>], verb: usize) -> Option<&'static str> {
    let inverted = words.get(verb + 1).is_some_and(|w| w.lower == "there");
    let index = if inverted { verb } else { verb.checked_sub(1)? };
    let finite = &words[verb];
    let first = words.get(index + 2)?;
    if !sentence_start(text, words, index)
        || inverted && !ends_question(text, first.end, &words[index + 3..])
    {
        return None;
    }
    let gap = &text[words[index + 1].end..first.start];
    let many = if horizontal(gap) {
        let noun = words.get(index + 3)?;
        if !horizontal(&text[first.end..noun.start]) {
            return None;
        }
        match first.text {
            "a" | "an" | "one"
                if count_noun(noun.text) && ends_noun_phrase(text, words, index + 3) =>
            {
                false
            }
            "two" | "three" | "four" | "five" | "six" | "seven" | "eight" | "nine" | "ten"
            | "some" | "any" | "no" | "many" | "multiple" | "several" | "both" | "few"
                if plural_count_noun(noun.text) =>
            {
                true
            }
            _ => return None,
        }
    } else {
        // The prose tokenizer skips digits. Accept just a separated count,
        // never a version, a URL, a range or a number across a line break.
        let number = gap.trim_matches([' ', '\t']);
        if !gap.starts_with([' ', '\t'])
            || !gap.ends_with([' ', '\t'])
            || !number.bytes().all(|b| b.is_ascii_digit())
        {
            return None;
        }
        let count = number.parse::<u32>().ok()?;
        if count == 1 && count_noun(first.text) && ends_noun_phrase(text, words, index + 2) {
            false
        } else if count != 1 && plural_count_noun(first.text) {
            true
        } else {
            return None;
        }
    };
    Some(match (finite.lower.as_str(), many) {
        ("is", true) => "are",
        ("was", true) => "were",
        ("are", false) => "is",
        ("were", false) => "was",
        _ => return None,
    })
}

fn quantity(
    text: &str,
    words: &[Word<'_>],
    index: usize,
    dialect: Dialect,
    punctuation: bool,
) -> Option<Edit> {
    let first = &words[index];
    let second = &words[index + 1];
    let noun = words.get(index + 2)?;
    if !horizontal(&text[second.end..noun.start])
        || !ends_noun_phrase(text, words, index + 2)
        || text[..first.start].ends_with(['"', '“', '‘', '\''])
    {
        return None;
    }
    if second.text == "few" && count_noun(noun.text) {
        return Some(Edit::one(
            noun.range(),
            "grammar.plural-noun",
            "grammar",
            format!("{}s", noun.text),
            "Use a plural noun after ‘a few’.",
        ));
    }
    if second.text != "some" {
        return None;
    }
    let correct = if plural_count_noun(noun.text) {
        "some"
    } else if count_noun(noun.text) {
        article("a", noun, dialect).unwrap_or("a")
    } else {
        return None;
    };
    Some(Edit::one(
        first.start..second.end,
        "grammar.determiner",
        "grammar",
        crate::punctuation::replacement_case(text, words, index, correct, punctuation),
        "Use one determiner before this noun.",
    ))
}

fn noun_agreement(index: usize, words: &[Word<'_>], text: &str) -> Option<Edit> {
    let noun = &words[index];
    let finite = &words[index + 1];
    // In "The word do is a verb", the word itself is being discussed.
    if noun.text == "word"
        && words.get(index + 2).is_some_and(|w| {
            matches!(
                w.text,
                "is" | "was" | "means" | "appears" | "has" | "can" | "refers"
            )
        })
    {
        return None;
    }
    let verb = finite.text;
    let plural = match verb {
        "is" => "are",
        "was" => "were",
        "has" => "have",
        "does" => "do",
        "holds" => "hold",
        "belongs" => "belong",
        "needs" => "need",
        "contains" => "contain",
        "includes" => "include",
        "requires" => "require",
        "shows" => "show",
        "looks" => "look",
        "seems" => "seem",
        "doesn't" => "don't",
        "doesn’t" => "don’t",
        "are" | "were" | "have" | "do" | "don't" | "don’t" => verb,
        _ => return None,
    };
    let singular = match verb {
        "are" => Some("is"),
        "were" => Some("was"),
        "have" => Some("has"),
        "do" => Some("does"),
        "don't" => Some("doesn't"),
        "don’t" => Some("doesn’t"),
        _ => None,
    };
    let single = count_noun(noun.text);
    if !single && !plural_count_noun(noun.text) {
        return None;
    }
    let starts_subject =
        |start: usize| sentence_start(text, words, start) && joined(text, &words[start..=index]);

    let fix_verb = |correct: &str, explanation: String| {
        Edit::one(
            finite.range(),
            "grammar.subject-verb-agreement",
            "grammar",
            correct.to_owned(),
            explanation,
        )
    };
    let determiner = words[index.checked_sub(1)?].lower.as_str();
    let definite = matches!(
        determiner,
        "the" | "these" | "those" | "my" | "your" | "his" | "her" | "our" | "their"
    );
    let direct = starts_subject(index - 1);
    let group = index.checked_sub(3).filter(|&start| starts_subject(start));
    let quantifier = group
        .filter(|&start| definite && words[start + 1].text == "of")
        .map(|start| words[start].lower.as_str());
    let many = matches!(
        quantifier,
        Some("most" | "some" | "all" | "both" | "many" | "several")
    );

    // "Most of the app is ready" can describe part of one app. Require a
    // plural verb as additional evidence before changing the noun itself.
    if single {
        let correct = singular?;
        if many || direct && matches!(determiner, "these" | "those") {
            let replacement = format!("{}s", noun.text);
            return Some(Edit::one(
                noun.range(),
                "grammar.plural-noun",
                "grammar",
                replacement.clone(),
                format!("Use the plural ‘{replacement}’ with ‘{verb}’ here."),
            ));
        }
        return (direct && (definite || matches!(determiner, "this" | "that"))).then(|| {
            fix_verb(
                correct,
                format!("‘{}’ is singular, so use ‘{correct}’ here.", noun.text),
            )
        });
    }
    // Require both the plural noun and a matching finite verb. "That" can
    // introduce a subject clause ("That files are missing is a problem").
    if direct && matches!(words[index - 1].text, "This" | "this") && verb == plural {
        let subject = &words[index - 1];
        return Some(Edit::one(
            subject.range(),
            "grammar.plural-demonstrative",
            "grammar",
            preserve_case(subject.text, "these"),
            format!("Use ‘these’ before the plural noun ‘{}’.", noun.text),
        ));
    }
    if verb != plural && (many || direct && definite) {
        return Some(fix_verb(
            plural,
            format!("‘{}’ is plural, so use ‘{plural}’ here.", noun.text),
        ));
    }
    let correct = singular?;
    let start = group?;
    let head = if matches!(quantifier, Some("one" | "each")) {
        words[start].text
    } else if words[start].lower == "the"
        && words[start + 1].is_lowercase()
        && matches!(
            words[start + 1].lower.as_str(),
            "copy" | "draft" | "list" | "record" | "set" | "summary"
        )
        && words[start + 2].text == "of"
    {
        words[start + 1].text
    } else {
        return None;
    };
    Some(fix_verb(
        correct,
        format!(
            "‘{head}’ is the singular subject here, so use ‘{correct}’ even though ‘{}’ is plural.",
            noun.text
        ),
    ))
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
    // Lowercase initialisms may start with a different sound than the letter suggests.
    let sound = match word {
        "usb" | "vpn" | "pdf" | "csv" | "css" | "json" => Some("a"),
        "api" | "ios" | "otp" | "sdk" | "xml" | "html" => Some("an"),
        "url" | "sql" => return None,
        _ => None,
    };
    if let Some(expected) = sound {
        return (article != expected).then_some(expected);
    }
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

pub(super) fn past_participle(word: &str, next: &str) -> Option<&'static str> {
    // A direct object helps distinguish "have send the message" from
    // noun phrases such as "have send and receive permissions".
    if matches!(
        next,
        "a" | "an"
            | "the"
            | "it"
            | "this"
            | "that"
            | "these"
            | "those"
            | "my"
            | "our"
            | "your"
            | "their"
    ) {
        match word {
            "send" => return Some("sent"),
            "write" => return Some("written"),
            "take" => return Some("taken"),
            "give" => return Some("given"),
            "see" => return Some("seen"),
            "choose" => return Some("chosen"),
            "receive" => return Some("received"),
            "finish" => return Some("finished"),
            "submit" => return Some("submitted"),
            "check" => return Some("checked"),
            "fix" => return Some("fixed"),
            "build" => return Some("built"),
            _ => {}
        }
    }
    Some(match word {
        // "Saw" is also a noun in phrases such as "have saw blades".
        "saw"
            if matches!(
                next,
                "me" | "us"
                    | "you"
                    | "him"
                    | "her"
                    | "them"
                    | "it"
                    | "this"
                    | "that"
                    | "the"
                    | "a"
                    | "an"
            ) =>
        {
            "seen"
        }
        "went" => "gone",
        "wrote" => "written",
        "took" => "taken",
        "ate" => "eaten",
        "spoke" => "spoken",
        "ran" => "run",
        "came" => "come",
        "gave" => "given",
        "chose" => "chosen",
        "knew" => "known",
        "drove" => "driven",
        "began" => "begun",
        "fell" => "fallen",
        "grew" => "grown",
        "threw" => "thrown",
        _ => return None,
    })
}

pub(super) fn participle(word: &str) -> bool {
    word.len() > 3 && word.ends_with("ed")
        || matches!(
            word,
            "been"
                | "bought"
                | "brought"
                | "built"
                | "caught"
                | "chosen"
                | "forgotten"
                | "given"
                | "kept"
                | "sold"
                | "spent"
                | "taught"
                | "understood"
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
