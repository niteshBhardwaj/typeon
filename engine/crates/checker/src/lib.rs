use language::Language;
use serde::{Deserialize, Serialize};
use std::borrow::Cow;
use std::ops::Range;

mod consistency;
mod context;
mod delivery;
mod dialect;
mod grammar;
mod guide;
mod language;
mod language_packs;
mod proofreading;
mod punctuation;
mod spelling;
mod style;
mod text;

pub const SCHEMA_VERSION: u32 = 1;

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Request {
    pub schema_version: u32,
    pub editor_id: String,
    pub paragraph_id: String,
    pub revision: u64,
    pub locale: String,
    pub text: String,
    pub preferences_version: u64,
    #[serde(default)]
    pub preferences: Option<CheckerPreferences>,
    #[serde(default)]
    pub consistency_only: bool,
    #[serde(default)]
    pub selection_tone_only: bool,
    #[serde(default)]
    pub language_mode: Option<String>,
    #[serde(default)]
    pub organization_guide: Option<guide::OrganizationGuide>,
}

#[derive(Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct CheckerPreferences {
    pub spelling: bool,
    pub grammar: bool,
    pub punctuation: bool,
    pub personal_words: Vec<String>,
    pub tone: bool,
    pub impact: bool,
}

impl Default for CheckerPreferences {
    fn default() -> Self {
        Self {
            spelling: true,
            grammar: true,
            punctuation: true,
            personal_words: Vec::new(),
            tone: false,
            impact: false,
        }
    }
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Analysis {
    pub schema_version: u32,
    pub editor_id: String,
    pub paragraph_id: String,
    pub revision: u64,
    pub preferences_version: u64,
    pub suggestions: Vec<Suggestion>,
    pub language: &'static str,
    #[serde(skip_serializing_if = "Vec::is_empty")]
    pub tones: Vec<delivery::ToneFinding>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub impact: Option<delivery::ImpactNote>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub guide: Option<guide::GuideResult>,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Suggestion {
    pub occurrence_id: String,
    pub rule_id: &'static str,
    pub category: &'static str,
    pub source: &'static str,
    pub start: usize,
    pub end: usize,
    pub original: String,
    pub replacements: Vec<String>,
    pub explanation: Cow<'static, str>,
}

#[derive(Debug, PartialEq, Eq)]
pub struct UnsupportedSchema;

struct Edit {
    range: Range<usize>,
    rule: &'static str,
    category: &'static str,
    replacements: Vec<String>,
    explanation: Cow<'static, str>,
}

impl Edit {
    fn one(
        range: Range<usize>,
        rule: &'static str,
        category: &'static str,
        replacement: String,
        explanation: impl Into<Cow<'static, str>>,
    ) -> Self {
        Self {
            range,
            rule,
            category,
            replacements: vec![replacement],
            explanation: explanation.into(),
        }
    }
}

pub fn analyze(request: Request) -> Result<Analysis, UnsupportedSchema> {
    if request.schema_version != SCHEMA_VERSION {
        return Err(UnsupportedSchema);
    }

    let text = &request.text;
    let mode = request.language_mode.as_deref().unwrap_or(&request.locale);
    let passages = if mode == "auto" {
        language::passages(text)
    } else {
        language::fixed_passages(text, Language::from_tag(mode))
    };
    let mut languages = passages.iter().filter_map(|passage| passage.language);
    let first = languages.next();
    let mixed = languages.any(|language| Some(language) != first);
    let language = if mixed {
        "mixed"
    } else {
        first.map_or("und", Language::tag)
    };
    let dialect = if request.preferences.is_some() {
        dialect::Dialect::from_locale(&request.locale)
    } else {
        dialect::Dialect::Neutral
    };
    let brand_requested = request
        .organization_guide
        .as_ref()
        .is_some_and(guide::OrganizationGuide::has_brand)
        && request
            .preferences
            .as_ref()
            .is_none_or(|settings| settings.tone);
    let preferences = request.preferences.unwrap_or_default();
    let mut feedback = delivery::Feedback::default();
    let all_english = first == Some(Language::English)
        && passages.iter().all(|passage| passage.language == first);
    let edits = if request.selection_tone_only {
        let english_selection = first == Some(Language::English) && !mixed;
        if preferences.tone && (english_selection || mode == "auto" && first.is_none()) {
            feedback = delivery::check_selection(text, english_selection);
        }
        std::mem::take(&mut feedback.edits)
    } else if request.consistency_only {
        if all_english {
            consistency::check(text)
        } else {
            Vec::new()
        }
    } else if all_english
        && passages.len() == 1
        && text[..passages[0].range.start].trim().is_empty()
        && text[passages[0].range.end..].trim().is_empty()
    {
        feedback = delivery::check(
            text,
            brand_requested || preferences.tone && dialect != dialect::Dialect::Neutral,
            preferences.impact && dialect == dialect::Dialect::Us,
            delivery::ReviewScope::Document {
                punctuation: preferences.punctuation,
            },
        );
        if !preferences.tone {
            feedback.edits.clear();
        }
        english_edits(
            text,
            dialect,
            &preferences,
            std::mem::take(&mut feedback.edits),
        )
    } else {
        passages
            .iter()
            .flat_map(|passage| {
                let section = &text[passage.range.clone()];
                let edits = match passage.language {
                    Some(Language::English) => {
                        english_edits(section, dialect, &preferences, Vec::new())
                    }
                    Some(language) => proofreading::check(section, language, &preferences),
                    None => Vec::new(),
                };
                edits.into_iter().map(move |mut edit| {
                    edit.range.start += passage.range.start;
                    edit.range.end += passage.range.start;
                    edit
                })
            })
            .collect()
    };

    let mut suggestions = serialize_edits(text, edits);
    let guide = request
        .organization_guide
        .filter(|_| !request.consistency_only && !request.selection_tone_only)
        .map(|policy| {
            policy.apply(
                text,
                &request.locale,
                &passages,
                &mut suggestions,
                (brand_requested && all_english).then_some(feedback.tones.as_slice()),
            )
        });
    Ok(Analysis {
        schema_version: SCHEMA_VERSION,
        editor_id: request.editor_id,
        paragraph_id: request.paragraph_id,
        revision: request.revision,
        preferences_version: request.preferences_version,
        suggestions,
        language,
        tones: feedback.tones,
        impact: feedback.impact,
        guide,
    })
}

fn english_edits(
    text: &str,
    dialect: dialect::Dialect,
    preferences: &CheckerPreferences,
    delivery_edits: Vec<Edit>,
) -> Vec<Edit> {
    let words = text::words(text);
    let mut edits = Vec::new();
    context::check(text, &words, preferences, &mut edits);
    if preferences.grammar {
        grammar::check(text, &words, dialect, preferences.punctuation, &mut edits);
    }
    if preferences.spelling {
        spelling::check(
            text,
            preferences.punctuation,
            &words,
            dialect,
            &preferences.personal_words,
            &mut edits,
        );
    }
    if preferences.punctuation {
        punctuation::check(text, &words, dialect, &mut edits);
    }
    // Prefer specific correctness fixes over a rewrite that covers the same text.
    let occupied = Occupied::new(&edits);
    let style_edits = delivery_edits
        .into_iter()
        .chain(style::check(text, &words, &occupied));
    edits.extend(style_edits.filter(|edit| !occupied.overlaps(&edit.range)));
    edits
}

// Sorted, merged intervals make both sentence and phrase checks logarithmic.
struct Occupied(Vec<Range<usize>>);

impl Occupied {
    fn new(edits: &[Edit]) -> Self {
        let mut ranges: Vec<_> = edits.iter().map(|e| e.range.clone()).collect();
        ranges.sort_unstable_by_key(|r| r.start);
        let mut merged: Vec<Range<usize>> = Vec::with_capacity(ranges.len());
        for range in ranges {
            if let Some(last) = merged.last_mut()
                && range.start <= last.end
            {
                last.end = last.end.max(range.end);
            } else {
                merged.push(range);
            }
        }
        Self(merged)
    }

    fn overlaps(&self, range: &Range<usize>) -> bool {
        let i = self.0.partition_point(|r| r.end <= range.start);
        self.0.get(i).is_some_and(|r| r.start < range.end)
    }
}

fn serialize_edits(text: &str, mut edits: Vec<Edit>) -> Vec<Suggestion> {
    // Delivery previews take priority over another style edit on the same sentence.
    edits.sort_by_key(|edit| (edit.range.start, edit.category != "delivery"));

    let mut suggestions = Vec::new();
    let (mut previous_byte, mut previous_offset) = (0, 0);
    for edit in edits {
        if edit.range.start < previous_byte {
            continue;
        }
        let original = &text[edit.range.clone()];
        let start = previous_offset + text[previous_byte..edit.range.start].encode_utf16().count();
        let end = start + original.encode_utf16().count();
        previous_byte = edit.range.end;
        previous_offset = end;
        suggestions.push(Suggestion {
            occurrence_id: format!("{}:{start}", edit.rule),
            rule_id: edit.rule,
            category: edit.category,
            source: "local",
            start,
            end,
            original: original.to_owned(),
            replacements: edit.replacements,
            explanation: edit.explanation,
        });
    }
    suggestions
}

#[cfg(test)]
mod tests {
    use super::*;

    fn request(text: &str) -> Request {
        Request {
            schema_version: SCHEMA_VERSION,
            editor_id: "editor".into(),
            paragraph_id: "p1".into(),
            revision: 7,
            locale: "en-US".into(),
            text: text.into(),
            preferences_version: 2,
            preferences: None,
            consistency_only: false,
            selection_tone_only: false,
            language_mode: None,
            organization_guide: None,
        }
    }

    #[test]
    fn protects_code_and_quoted_replies_in_both_language_modes() {
        for newline in ["\n", "\r\n", "\r"] {
            let prefix = [
                "👋 Here is the example.",
                "  ~~~~text",
                "I recieved a file.",
                "~~~",
                "I recieved another file.",
                "```",
                "I recieved this file.",
                "~~~~~",
                "   > I recieved your message.",
                "",
            ]
            .join(newline);
            let text = format!("{prefix}I recieved your letter.");
            for mode in [None, Some("auto")] {
                let mut snapshot = request(&text);
                snapshot.language_mode = mode.map(str::to_owned);
                let changes = analyze(snapshot).unwrap().suggestions;
                assert_eq!(changes.len(), 1, "{mode:?} {newline:?}");
                assert_eq!(changes[0].start, prefix.encode_utf16().count() + 2);
                assert_eq!(changes[0].replacements[0], "received");
            }
        }
        for fence in ["~~~", "````"] {
            let text = format!("{fence}\nI recieved the file.\n```\nI recieved it.");
            assert!(analyze(request(&text)).unwrap().suggestions.is_empty());
        }
    }

    #[test]
    fn protects_code_in_consistency_and_selection_reviews() {
        let mut dates = request(
            "We met on 2026-04-16.\n~~~\nWe met on April 18, 2026.\n~~~\n> We met on April 20, 2026.",
        );
        dates.consistency_only = true;
        assert!(analyze(dates).unwrap().suggestions.is_empty());
        let mut selection = request("~~~\nSend the report by Friday!!\n~~~");
        selection.selection_tone_only = true;
        selection.preferences = Some(CheckerPreferences {
            tone: true,
            ..Default::default()
        });
        let result = analyze(selection).unwrap();
        assert!(result.suggestions.is_empty() && result.tones.is_empty());
    }

    #[test]
    fn checks_real_words_with_local_context_and_utf16_spans() {
        let text =
            "📝 Please advice us. She don’t know. I dont have your email. Check my calender.";
        let changes = analyze(request(text)).unwrap().suggestions;
        let expected = ["advise", "doesn’t", "don’t", "calendar"];
        assert_eq!(
            changes
                .iter()
                .map(|s| s.replacements[0].as_str())
                .collect::<Vec<_>>(),
            expected
        );
        for item in changes {
            assert_eq!(
                String::from_utf16(&text.encode_utf16().collect::<Vec<_>>()[item.start..item.end])
                    .unwrap(),
                item.original
            );
        }
    }

    #[test]
    fn short_english_phrases_work_in_automatic_mode() {
        for (text, expected) in [
            ("I dont know.", "don't"),
            ("We need teh map.", "the"),
            ("I saw an red kite.", "a"),
            ("Please call,soon.", ", "),
            ("He dont know.", "doesn't"),
            ("Please advice us.", "advise"),
            ("We left. teh invoice was late.", "The"),
        ] {
            let mut snapshot = request(text);
            snapshot.language_mode = Some("auto".into());
            let result = analyze(snapshot).unwrap();
            assert_eq!(result.language, "en", "{text}");
            assert_eq!(result.suggestions.len(), 1, "{text}");
            assert_eq!(result.suggestions[0].replacements[0], expected, "{text}");
        }
        for text in [
            "Your invited guests arrived.",
            "We met Dr. Teh.",
            "Meet Jane Teh today.",
        ] {
            assert!(
                analyze(request(text)).unwrap().suggestions.is_empty(),
                "{text}"
            );
        }
    }

    #[test]
    fn preserves_technical_vocabulary_and_still_corrects_neighboring_typos() {
        for text in [
            "Please check the app's wifi connection.",
            "The frontend and backend share an api.",
            "The file contains json and yaml.",
            "I have a usb drive and a vpn.",
            "Please check the url in the repo.",
            "The app uses an sdk and sends an otp.",
            "The css and csv files are ready.",
        ] {
            let result = analyze(request(text)).unwrap();
            assert!(
                result.suggestions.is_empty(),
                "{text}: {:?}",
                result
                    .suggestions
                    .iter()
                    .map(|s| &s.original)
                    .collect::<Vec<_>>()
            );
        }
        let result = analyze(request("Please open teh app.")).unwrap();
        assert_eq!(result.suggestions.len(), 1);
        assert_eq!(result.suggestions[0].replacements[0], "the");
    }

    #[test]
    fn tone_punctuation_obeys_both_preferences_and_selection_scope() {
        for (tone, punctuation, selection, expect_edit) in [
            (true, true, false, true),
            (false, true, false, false),
            (true, false, false, false),
            (true, true, true, false),
        ] {
            let mut snapshot = request("Great news!!");
            snapshot.language_mode = Some("auto".into());
            snapshot.selection_tone_only = selection;
            snapshot.preferences = Some(CheckerPreferences {
                tone,
                punctuation,
                ..Default::default()
            });
            let edits = analyze(snapshot).unwrap().suggestions;
            assert_eq!(edits.len(), usize::from(expect_edit));
            if expect_edit {
                assert_eq!(edits[0].category, "delivery");
                assert_eq!(edits[0].original, "!!");
                assert_eq!(edits[0].replacements[0], "!");
            }
        }
    }

    #[test]
    fn everyday_edits_compose_at_utf16_offsets_in_both_language_modes() {
        let cases = include_str!("../../../../fixtures/everyday-english.tsv");
        for row in cases.lines().skip(1) {
            let (text, expected) = row.split_once('\t').unwrap();
            for mode in [None, Some("auto")] {
                let mut snapshot = request(text);
                snapshot.language_mode = mode.map(str::to_owned);
                let result = analyze(snapshot).unwrap();
                if text == expected {
                    assert!(result.suggestions.is_empty(), "{text}");
                }
                let mut output: Vec<_> = text.encode_utf16().collect();
                for edit in result.suggestions.iter().rev() {
                    assert_eq!(
                        String::from_utf16(&output[edit.start..edit.end]).unwrap(),
                        edit.original,
                        "{text}"
                    );
                    output.splice(edit.start..edit.end, edit.replacements[0].encode_utf16());
                }
                assert_eq!(
                    String::from_utf16(&output).unwrap(),
                    expected,
                    "{mode:?}: {text}"
                );
                if text != expected {
                    let mut corrected = request(expected);
                    corrected.language_mode = mode.map(str::to_owned);
                    assert!(
                        analyze(corrected).unwrap().suggestions.is_empty(),
                        "unexpected follow-up correction for {expected}"
                    );
                }
            }
        }
    }

    #[test]
    fn spelling_does_not_reintroduce_disabled_contractions() {
        for text in [
            "I dont know. I think ive seen teh file.",
            "He didnt call. It doesnt work. Read teh email.",
            "I hope youre ready. I think theyre on teh way.",
            "I couldnt find teh report. I guess weve finished.",
            "We wouldve found teh report. She shouldve called.",
            "I wont go. We arent ready. They couldnt find teh report.",
            "He hasnt replied. I wasnt sure about teh file.",
        ] {
            let mut snapshot = request(text);
            snapshot.preferences = Some(CheckerPreferences {
                punctuation: false,
                ..Default::default()
            });
            let edits = analyze(snapshot).unwrap().suggestions;
            assert_eq!(edits.len(), 1, "{text}");
            assert_eq!(edits[0].original, "teh");
            assert_eq!(edits[0].replacements[0], "the");
        }
    }

    #[test]
    fn combined_contractions_respect_both_switches_and_dictionary_entries() {
        for text in ["They isnt ready.", "We hasnt finished.", "She arent here."] {
            let word = text.split_whitespace().nth(1).unwrap();
            for (grammar, punctuation, personal_words) in [
                (false, true, vec![]),
                (true, false, vec![]),
                (true, true, vec![word.to_owned()]),
            ] {
                let mut snapshot = request(text);
                snapshot.preferences = Some(CheckerPreferences {
                    grammar,
                    punctuation,
                    personal_words,
                    ..Default::default()
                });
                assert!(analyze(snapshot).unwrap().suggestions.is_empty(), "{text}");
            }
        }
    }

    #[test]
    fn question_agreement_respects_preferences_and_skips_ambiguous_subjects() {
        let mut snapshot = request("It is late. do she need help?");
        snapshot.preferences = Some(CheckerPreferences {
            punctuation: false,
            ..Default::default()
        });
        let result = analyze(snapshot).unwrap();
        assert_eq!(result.suggestions.len(), 1);
        assert_eq!(result.suggestions[0].replacements[0], "does");
        for (text, word) in [
            ("Why dont he know?", "dont"),
            ("Why doesnt they call?", "doesnt"),
            ("Why havent she replied?", "havent"),
            ("Why isnt they ready?", "isnt"),
        ] {
            for (grammar, punctuation, personal_words) in [
                (false, true, vec![]),
                (true, false, vec![]),
                (true, true, vec![word.to_owned()]),
            ] {
                let mut snapshot = request(text);
                snapshot.preferences = Some(CheckerPreferences {
                    grammar,
                    punctuation,
                    personal_words,
                    ..Default::default()
                });
                assert!(analyze(snapshot).unwrap().suggestions.is_empty(), "{text}");
            }
        }
        for text in [
            "I wonder where are she and her sister going.",
            "She wrote “Are he ready?” as an example.",
            "Are `x` he ready?",
            "Do she\nlike music?",
            "Were it not for the delay, would he be here?",
        ] {
            let result = analyze(request(text)).unwrap();
            assert!(
                !result.suggestions.iter().any(|s| s.category == "grammar"),
                "{text}"
            );
        }
    }

    #[test]
    fn inflects_questions_and_perfect_verbs_in_context() {
        for (text, original, correction) in [
            ("Does the meeting starts at noon?", "starts", "start"),
            ("When does our class finishes?", "finishes", "finish"),
            ("Did your session began on time?", "began", "begin"),
            ("Does this call ends at five?", "ends", "end"),
            ("Did you went there?", "went", "go"),
            ("Why did she wrote that?", "wrote", "write"),
            ("Did you not took the bus?", "took", "take"),
            ("Who did she met?", "met", "meet"),
            ("Did he has a ticket?", "has", "have"),
            ("We have ran out of time.", "ran", "run"),
            ("He has wrote a letter.", "wrote", "written"),
            ("She has already ate lunch.", "ate", "eaten"),
            ("We've spoke before.", "spoke", "spoken"),
            ("I should of went home.", "of went", "have gone"),
            ("The team has began the project.", "began", "begun"),
            ("Thanks for youre help.", "youre", "your"),
            ("Your welcome.", "Your", "You're"),
            ("Your welcome to join us.", "Your", "You're"),
        ] {
            let mut snapshot = request(text);
            snapshot.language_mode = Some("auto".into());
            let result = analyze(snapshot).unwrap();
            assert_eq!(result.suggestions.len(), 1, "{text}");
            let suggestion = &result.suggestions[0];
            assert_eq!(suggestion.original, original, "{text}");
            assert_eq!(suggestion.replacements[0], correction, "{text}");
        }
        for text in [
            "The meeting starts at noon. Are you coming?",
            "Did the meeting scheduled for today take place?",
            "Does the course started last week include a test?",
            "Does the meeting start at noon?",
            "She wrote “Does the call ends now?” on the board.",
            "What I did went wrong.",
            "Everything she did has consequences.",
            "The offer I had went away.",
            "Did you have time?",
            "Did you? We went yesterday.",
            "I have `had` lunch.",
            "I could of course send the message.",
            "Your welcome message arrived.",
            "Your welcome to the team was warm.",
            "She wrote the letter yesterday.",
        ] {
            let result = analyze(request(text)).unwrap();
            assert!(
                !result.suggestions.iter().any(|s| s.category == "grammar"),
                "{text}"
            );
        }
    }

    #[test]
    fn spanish_agreement_preserves_singular_subjects() {
        for (text, expected) in [
            ("Nosotras tienen una pregunta.", Some("tenemos")),
            ("¿Nosotros tiene una reunión hoy?", Some("tenemos")),
            ("Uno de nosotros tiene una pregunta.", None),
            ("Nosotras tenemos una pregunta.", None),
        ] {
            let mut snapshot = request(text);
            snapshot.language_mode = Some("auto".into());
            let result = analyze(snapshot).unwrap();
            assert_eq!(result.language, "es", "{text}");
            let agreement = result.suggestions.iter().find(|s| s.category == "grammar");
            assert_eq!(
                agreement.map(|s| s.replacements[0].as_str()),
                expected,
                "{text}"
            );
        }
    }

    #[test]
    fn spelling_respects_inflections_and_avoids_weak_guesses() {
        for (word, expected) in [
            ("succeded", "succeeded"),
            ("recieved", "received"),
            ("planingg", "planing"),
            ("begining", "beginning"),
        ] {
            let result = analyze(request(&format!("We tried {word} yesterday."))).unwrap();
            let edit = result
                .suggestions
                .iter()
                .find(|s| s.original == word)
                .unwrap();
            assert_eq!(edit.replacements[0], expected, "{word}");
        }

        for text in [
            "We finished disking the field.",
            "She speaks chinese at home.",
        ] {
            let result = analyze(request(text)).unwrap();
            assert!(!result.suggestions.iter().any(|s| {
                s.replacements
                    .iter()
                    .any(|r| matches!(r.as_str(), "risking" | "chines"))
            }));
        }
    }

    #[test]
    fn combines_sentence_case_and_contraction() {
        let edits = analyze(request("All done. lets meet soon."))
            .unwrap()
            .suggestions;
        assert_eq!(edits.len(), 1);
        assert_eq!(edits[0].replacements[0], "Let's");
    }

    #[test]
    fn corrects_finite_and_base_verbs_without_changing_inverted_questions() {
        for (text, original, expected) in [
            ("My sister have the answer.", "have", "has"),
            ("We needs more room.", "needs", "need"),
            ("He go home early.", "go", "goes"),
            ("We want too go now.", "too", "to"),
            ("I am trying too finish.", "too", "to"),
            ("She can speaks clearly.", "speaks", "speak"),
            ("We did not went there.", "went", "go"),
            ("I didn’t knew that.", "knew", "know"),
            ("They should brings lunch.", "brings", "bring"),
            ("Please send you're notes.", "you're", "your"),
        ] {
            let result = analyze(request(text)).unwrap();
            let change = result
                .suggestions
                .iter()
                .find(|s| s.original == original)
                .unwrap_or_else(|| panic!("No correction for {text}"));
            assert_eq!(change.replacements[0], expected, "{text}");
        }
        for text in [
            "Did she have a choice?",
            "Does he go home early?",
            "Will she have time?",
            "Could he need help?",
            "Can he do this?",
            "Should she go now?",
            "I suggest he go home.",
            "You and he have a meeting.",
            "They look forward to work tomorrow.",
            "I look forward to work.",
            "He did not. Went home.",
            "She can `write` notes.",
            "The can holds water.",
            "We did tests yesterday.",
        ] {
            let result = analyze(request(text)).unwrap();
            assert!(
                !result.suggestions.iter().any(|s| s.category == "grammar"),
                "{text}"
            );
        }
    }

    #[test]
    fn preserves_first_person_contractions_and_routes_short_replies() {
        for (text, expected) in [
            ("i'm happy.", "I'm"),
            ("i’ll call you.", "I’ll"),
            ("i'd like to know.", "I'd"),
            ("i've done it.", "I've"),
            ("i agree.", "I"),
            ("i think so.", "I"),
            ("i won't go.", "I"),
            ("im fine.", "I'm"),
            ("Im ready.", "I'm"),
            ("its raining.", "it's"),
        ] {
            let mut snapshot = request(text);
            snapshot.language_mode = Some("auto".into());
            let result = analyze(snapshot).unwrap();
            assert_eq!(result.suggestions.len(), 1, "{text}");
            assert_eq!(result.suggestions[0].replacements[0], expected, "{text}");
        }
        for text in [
            "The variable i was zero.",
            "Item i was correct.",
            "I'm happy.",
            "I'll call later.",
        ] {
            assert!(
                analyze(request(text)).unwrap().suggestions.is_empty(),
                "{text}"
            );
        }
        let mut r = request("i'm happy. i'll call and i'd love to talk.");
        r.preferences = Some(CheckerPreferences {
            punctuation: false,
            ..Default::default()
        });
        assert!(analyze(r).unwrap().suggestions.is_empty());
    }

    #[test]
    fn recognizes_embedded_subjunctives_and_complete_plans() {
        for text in [
            "I suggest that she have a rest.",
            "We insisted that he do the work.",
            "It is crucial that he have a key.",
            "Their going to the beach tomorrow was a surprise.",
            "I object to their going to the park tonight.",
            "Their going to the office today matters.",
            "Their going to visit their parents was unexpected.",
            "They want too much.",
            "I am going too fast.",
        ] {
            let result = analyze(request(text)).unwrap();
            assert!(
                !result.suggestions.iter().any(|s| s.category == "grammar"),
                "{text}"
            );
        }
        for text in [
            "Their going to the beach tomorrow.",
            "Their going to the office today!",
        ] {
            assert!(
                analyze(request(text))
                    .unwrap()
                    .suggestions
                    .iter()
                    .any(|s| s.original == "Their" && s.replacements[0] == "They're"),
                "{text}"
            );
        }
    }

    #[test]
    fn checks_prose_boundaries_and_pronouns_without_editing_code_or_domains() {
        for (text, original, expected) in [
            ("🍀 The rain stopped.We left.", ".", ". "),
            ("They are ready.I can start.", ".", ". "),
            ("I am going home.I'll call later.", ".", ". "),
            ("The rain stopped..", "..", "."),
            ("It was cold.. We went home.", "..", "."),
            ("i agree with you.", "i", "I"),
            ("Thanks, i appreciate it.", "i", "I"),
        ] {
            let result = analyze(request(text)).unwrap();
            assert!(
                result
                    .suggestions
                    .iter()
                    .any(|s| s.original == original && s.replacements[0] == expected),
                "{text}"
            );
        }
        for text in [
            "See https://example.org/ready.We for details.",
            "Open changed.We in the editor.",
            "Visit indeed.It for details.",
            "Use `done.We are ready..` here.",
            "It was late... We waited.",
            "Great news!!",
            "Use the file ready.txt in this folder.",
            "He met Dr.Smith yesterday.",
            "We met at 5 p.m. on Friday.",
        ] {
            let result = analyze(request(text)).unwrap();
            assert!(
                !result
                    .suggestions
                    .iter()
                    .any(|s| s.category == "punctuation"),
                "{text}"
            );
        }
    }

    #[test]
    fn separates_clauses_without_touching_timestamps_or_emphasis() {
        for (text, original, expected) in [
            ("When we arrive will you call?", "arrive", "arrive,"),
            ("Who called?Did anyone answer?", "?", "? "),
            ("Come in!We saved a seat.", "!", "! "),
            ("Hello!I am here.", "!", "! "),
            ("Can I come in?I need help.", "?", "? "),
            ("Bring two things:water and fruit.", ":", ": "),
        ] {
            let result = analyze(request(text)).unwrap();
            assert!(
                result
                    .suggestions
                    .iter()
                    .any(|s| s.original == original && s.replacements[0] == expected),
                "{text}"
            );
        }
        for text in [
            "We start at 09:30.",
            "Yes!!",
            "Use the file data.csv.",
            "We met Dr. Chen.",
            "Wait... I have an idea.",
            "Use the value name::field.",
            "Before we leave the room, check the lock.",
            "When we meet again, will you stay?",
        ] {
            let result = analyze(request(text)).unwrap();
            assert!(
                !result
                    .suggestions
                    .iter()
                    .any(|s| s.category == "punctuation"),
                "{text}"
            );
        }
    }

    #[test]
    fn optional_rewrites_keep_number_and_avoid_ambiguous_referents() {
        for (text, expected) in [
            (
                "Please ascertain the location of our files.",
                "find out where our files are",
            ),
            (
                "Ascertain the location of the nearest exit.",
                "Find out where the nearest exit is",
            ),
            ("The fireman helped with the rescue.", "firefighter"),
            ("We called the firemen to the blaze.", "firefighters"),
        ] {
            let result = analyze(request(text)).unwrap();
            assert!(
                result
                    .suggestions
                    .iter()
                    .any(|s| s.replacements[0] == expected),
                "{text}"
            );
        }
        for text in [
            "The fireman tended the boiler during the drill.",
            "Please ascertain the location of the file on the server.",
            "Please ascertain the location of the key and the document.",
            "The record said “firemen” in the report on the blaze.",
        ] {
            let result = analyze(request(text)).unwrap();
            assert!(
                !result
                    .suggestions
                    .iter()
                    .any(|s| matches!(s.category, "fluency" | "vocabulary")),
                "{text}"
            );
        }
    }

    #[test]
    fn handles_complements_plural_subjects_and_dialogue() {
        let text = "Our colleagues needs help. Lets talk. I look forward to meeting you. She said “Wait!” They have went home.";
        let a = analyze(request(text)).unwrap();
        assert_eq!(
            a.suggestions
                .iter()
                .map(|s| s.replacements[0].as_str())
                .collect::<Vec<_>>(),
            ["need", "Let's", "said,", "gone"]
        );
        for text in [
            "He lets me go.",
            "Their going to college was a surprise.",
            "The list of requests is long.",
            "No files were lost.",
            "We moved forward to see the stage.",
        ] {
            assert!(
                analyze(request(text)).unwrap().suggestions.is_empty(),
                "{text}"
            );
        }
    }

    #[test]
    fn context_respects_boundaries_and_preferences() {
        for text in [
            "Your advice is helpful. Please advise us.",
            "We use a calender at the mill.",
            "Your email is ready. It’s raining.",
            "Your wrong answer was a surprise.",
            "Please `advice` us. My\ncalender is new.",
            "A cafe near the station.",
        ] {
            assert!(
                analyze(request(text)).unwrap().suggestions.is_empty(),
                "{text}"
            );
        }
        let mut r = request("Please advice me. I dont agree. Use teh file.");
        r.preferences = Some(CheckerPreferences {
            grammar: false,
            punctuation: false,
            personal_words: vec!["teh".into(), "dont".into()],
            ..Default::default()
        });
        assert!(analyze(r).unwrap().suggestions.is_empty());
    }

    #[test]
    fn repeated_spelling_alternatives_retain_both_ranges() {
        let mut input = request("She sings beautifull. He sings beautifull.");
        input.language_mode = Some("auto".into());
        let changes = analyze(input).unwrap().suggestions;
        let ranges: Vec<_> = changes
            .iter()
            .filter(|s| s.replacements.iter().any(|value| value == "beautifully"))
            .map(|s| (s.start, s.end))
            .collect();
        assert_eq!(ranges, [(10, 20), (31, 41)]);
    }

    #[test]
    fn spelling_cache_keeps_case_and_occurrences_independent() {
        let changes = analyze(request(
            "Maintanance takes alot of time. Teh team sent teh recipts.",
        ))
        .unwrap()
        .suggestions;
        assert_eq!(
            changes
                .iter()
                .map(|s| s.replacements[0].as_str())
                .collect::<Vec<_>>(),
            ["Maintenance", "a lot", "The", "the", "receipts"]
        );
        assert!(changes.windows(2).all(|p| p[0].end <= p[1].start));
    }

    #[test]
    fn repeated_function_words_form_one_edit_per_run() {
        let result = analyze(request(
            "😀 The the the box. Use a a a apple.\r\nGo to to\tto to town.",
        ))
        .unwrap();
        let changes: Vec<_> = result
            .suggestions
            .iter()
            .map(|s| (s.original.as_str(), s.replacements[0].as_str()))
            .collect();
        assert_eq!(
            changes,
            [
                ("The the the", "The"),
                ("a a a", "an"),
                ("to to\tto to", "to")
            ]
        );
    }

    #[test]
    fn repeated_function_words_respect_boundaries() {
        let result = analyze(request(
            "We had had enough. The\r\nthe box. Go to, to town.",
        ))
        .unwrap();
        assert!(
            result
                .suggestions
                .iter()
                .all(|s| s.rule_id != "grammar.repeated-word")
        );
    }

    #[test]
    fn repeated_matches_have_distinct_spans_and_ids() {
        let analysis = analyze(request("😀 We was ready. I was ready.\r\nWe was ready.")).unwrap();
        let matches: Vec<_> = analysis
            .suggestions
            .iter()
            .map(|item| {
                (
                    item.start,
                    item.end,
                    item.original.as_str(),
                    item.replacements[0].as_str(),
                )
            })
            .collect();
        assert_eq!(matches, [(6, 9, "was", "were"), (34, 37, "was", "were")]);
        assert_ne!(
            analysis.suggestions[0].occurrence_id,
            analysis.suggestions[1].occurrence_id
        );
    }

    #[test]
    fn preserves_the_snapshot_revision_and_counts_an_emoji_as_two_utf16_units() {
        let text = "😀 We was ready.";
        let mut snapshot = request(text);
        snapshot.revision = 42;
        let analysis = analyze(snapshot).unwrap();
        assert_eq!(analysis.editor_id, "editor");
        assert_eq!(analysis.paragraph_id, "p1");
        assert_eq!(analysis.revision, 42);
        assert_eq!(analysis.preferences_version, 2);
        assert_eq!(analysis.suggestions.len(), 1);
        let suggestion = &analysis.suggestions[0];
        assert_eq!((suggestion.start, suggestion.end), (6, 9));
        let utf16: Vec<_> = text.encode_utf16().collect();
        assert_eq!(
            String::from_utf16(&utf16[suggestion.start..suggestion.end]).unwrap(),
            suggestion.original
        );
    }

    #[test]
    fn leaves_other_text_and_locales_alone() {
        for text in ["", "I was ready.", "SomeWe was ready."] {
            assert!(analyze(request(text)).unwrap().suggestions.is_empty());
        }
        let mut french = request("We was ready.");
        french.locale = "fr-FR".into();
        assert!(analyze(french).unwrap().suggestions.is_empty());
    }

    #[test]
    fn ranks_replacements_at_each_occurrence_deterministically() {
        let analysis = analyze(request("😀 Use teh other box, not teh red box.")).unwrap();
        assert_eq!(analysis.suggestions.len(), 2);
        let [first, second] = analysis.suggestions.as_slice() else {
            unreachable!()
        };
        assert_eq!(first.category, "spelling");
        assert_eq!(first.original, "teh");
        assert_eq!((first.start, first.end), (7, 10));
        assert_eq!(first.replacements[0], "the");
        assert!(first.replacements.len() > 1);
        assert_eq!(first.replacements, second.replacements);
        assert_ne!(first.occurrence_id, second.occurrence_id);
    }

    #[test]
    fn checks_common_agreement_article_and_modal_errors_in_context() {
        let analysis = analyze(request(
            "He have the form. A hour later, they could of arrived.",
        ))
        .unwrap();
        let changes: Vec<_> = analysis
            .suggestions
            .iter()
            .map(|item| (&item.original[..], &item.replacements[0][..]))
            .collect();
        assert_eq!(changes, [("have", "has"), ("A", "An"), ("of", "have")]);
        let valid = analyze(request(
            "I wish she were here. You could of course call. An uninformed reader may guess.",
        ))
        .unwrap();
        assert!(valid.suggestions.is_empty());
    }

    #[test]
    fn uses_the_head_of_simple_noun_phrases_for_agreement() {
        let analysis = analyze(request(
            "😀 This is an test. The files is ready. The list of changes are ready.",
        ))
        .unwrap();
        let changes: Vec<_> = analysis
            .suggestions
            .iter()
            .map(|item| (item.original.as_str(), item.replacements[0].as_str()))
            .collect();
        assert_eq!(changes, [("an", "a"), ("is", "are"), ("are", "is")]);
        let valid = analyze(request("The files are ready. The list of changes is ready. One of the files is ready. The United States is ready.")).unwrap();
        assert!(valid.suggestions.is_empty());
    }

    #[test]
    fn checks_count_nouns_and_the_head_of_quantified_subjects() {
        for (sentence, original, replacement) in [
            ("Most of the feature are working.", "feature", "features"),
            ("Some of our app were offline.", "app", "apps"),
            ("These button are hidden.", "button", "buttons"),
            ("This features are not working.", "This", "These"),
            ("this files have names.", "this", "these"),
            ("This errors were fixed.", "This", "These"),
            ("This suggestions don't help.", "This", "These"),
            ("The application are open.", "are", "is"),
            ("This field have a label.", "have", "has"),
            ("The features is working.", "is", "are"),
            ("Most of the apps has a menu.", "has", "have"),
            ("Both of those windows was open.", "was", "were"),
            ("One of the options are missing.", "are", "is"),
            ("Each of the files have a name.", "have", "has"),
            ("The list of changes were saved.", "were", "was"),
        ] {
            let result = analyze(request(sentence)).unwrap();
            let grammar: Vec<_> = result
                .suggestions
                .iter()
                .filter(|item| item.category == "grammar")
                .map(|item| (item.original.as_str(), item.replacements[0].as_str()))
                .collect();
            assert_eq!(grammar, [(original, replacement)], "{sentence}");
        }
    }

    #[test]
    fn avoids_count_noun_edits_in_ambiguous_or_protected_contexts() {
        for sentence in [
            "Most of the app is working.",
            "Some of the document was missing.",
            "One of the apps has a menu.",
            "The list of files is ready.",
            "The names of the files are correct.",
            "The app and the website are working.",
            "If the app were ready, we would release it.",
            "I suggest that the application have a menu.",
            "These feature work by local artists.",
            "This features work by local artists.",
            "That files are missing is a problem.",
            "This changes how we work.",
            "This file is ready.",
            "I typed 'This files are ready' twice.",
            "This\nfiles are ready.",
            "The App Are Ready is a title.",
            "I typed 'The app are ready' twice.",
            "Use `The app are ready` as a test.",
            "Most of the\nfeature are working.",
        ] {
            assert!(
                !analyze(request(sentence))
                    .unwrap()
                    .suggestions
                    .iter()
                    .any(|item| item.category == "grammar"),
                "{sentence}"
            );
        }
    }

    #[test]
    fn explains_the_actual_subject_and_opening_sound() {
        let checked = analyze(request(
            "This is an test. The files is ready. The list of changes are ready. A hour later, you was expected.",
        ))
        .unwrap();
        let explanation = |index: usize| checked.suggestions[index].explanation.as_ref();
        assert_eq!(checked.suggestions.len(), 5);
        assert!(explanation(0).contains("‘test’ starts with a consonant sound"));
        assert!(explanation(1).contains("‘files’ is plural"));
        assert!(explanation(2).contains("‘list’ is the singular subject"));
        assert!(explanation(3).contains("‘hour’ starts with a vowel sound"));
        assert!(explanation(4).contains("Use ‘were’ with ‘you’"));
    }

    #[test]
    fn checks_punctuation_and_casing_without_touching_names_or_structured_text() {
        let no_change = "Saoirse met Ncuti and Đạt. See https://example.org/teh, 1,234.56, and `teh,it`. Send e.g. an example to ncuti@example.org.";
        assert!(analyze(request(no_change)).unwrap().suggestions.is_empty());
        let analysis =
            analyze(request("I will go ,then return. please wait; i will call.")).unwrap();
        let changes: Vec<_> = analysis
            .suggestions
            .iter()
            .map(|item| (&item.original[..], &item.replacements[0][..]))
            .collect();
        assert_eq!(changes, [(" ,", ", "), ("please", "Please"), ("i", "I")]);
        assert!(
            analysis
                .suggestions
                .iter()
                .all(|item| item.category == "punctuation")
        );
    }

    #[test]
    fn chooses_regional_spelling_grammar_and_title_punctuation() {
        for (locale, text, expected) in [
            (
                "en-US",
                "Mr Shah saw a herb of that colour.",
                vec![("Mr", "Mr."), ("a", "an"), ("colour", "color")],
            ),
            (
                "en-GB",
                "Mr. Shah saw an herb of that color.",
                vec![("Mr.", "Mr"), ("an", "a"), ("color", "colour")],
            ),
            (
                "en-CA",
                "Dr Shah asked us to organise the color samples.",
                vec![("Dr", "Dr."), ("organise", "organize"), ("color", "colour")],
            ),
            (
                "en-AU",
                "They analyze the aluminum samples.",
                vec![("analyze", "analyse"), ("aluminum", "aluminium")],
            ),
            (
                "en-IN",
                "Can you prepone the color review by an hour?",
                vec![("color", "colour")],
            ),
        ] {
            let mut snapshot = request(text);
            snapshot.locale = locale.into();
            snapshot.preferences = Some(CheckerPreferences::default());
            let result = analyze(snapshot).unwrap();
            assert_eq!(
                result
                    .suggestions
                    .iter()
                    .map(|suggestion| (
                        suggestion.original.as_str(),
                        suggestion.replacements[0].as_str()
                    ))
                    .collect::<Vec<_>>(),
                expected,
                "{locale}"
            );
        }
    }

    #[test]
    fn filters_categories_and_personal_terms_before_resolving_overlaps() {
        let mut snapshot = request("We was in teh hall ,waiting for the colour chart.");
        snapshot.preferences = Some(CheckerPreferences {
            grammar: false,
            punctuation: false,
            personal_words: vec!["TEH".into(), "Colour".into()],
            ..CheckerPreferences::default()
        });
        assert!(analyze(snapshot).unwrap().suggestions.is_empty());
        let mut snapshot = request("We was in teh hall ,waiting.");
        snapshot.preferences = Some(CheckerPreferences {
            spelling: false,
            ..CheckerPreferences::default()
        });
        let result = analyze(snapshot).unwrap();
        assert_eq!(
            result
                .suggestions
                .iter()
                .map(|suggestion| suggestion.category)
                .collect::<Vec<_>>(),
            ["grammar", "punctuation"]
        );
    }

    #[test]
    fn ranks_sentence_alternatives_and_preserves_names_numbers_and_conditions() {
        let sentence = "In the event that Mira approves, send 12 kits by 9 a.m. in order to meet the deadline.";
        let result = analyze(request(&format!("😀 Ready. {sentence}"))).unwrap();
        let item = result
            .suggestions
            .iter()
            .find(|item| item.category == "clarity")
            .unwrap();
        assert_eq!(
            (item.start, item.end),
            (10, 10 + sentence.encode_utf16().count())
        );
        assert_eq!(item.original, sentence);
        assert_eq!(
            item.replacements,
            [
                "If Mira approves, send 12 kits by 9 a.m. to meet the deadline.",
                "If Mira approves, send 12 kits by 9 a.m. in order to meet the deadline."
            ]
        );

        let result = analyze(request("Mira said “In order to finish, send it now.”")).unwrap();
        assert!(
            result
                .suggestions
                .iter()
                .all(|item| item.category != "clarity")
        );
    }

    #[test]
    fn concise_phrases_work_in_automatic_mode() {
        for (template, phrase, concise) in [
            ("The lab {} Paris.", "is located in", "is in"),
            ("The labs {} Paris.", "are located in", "are in"),
            ("The lab {} Paris.", "was located in", "was in"),
            ("The labs {} Paris.", "were located in", "were in"),
            (
                "The group {} the board.",
                "is also referred to as",
                "is also called",
            ),
            (
                "The groups {} boards.",
                "are also referred to as",
                "are also called",
            ),
            (
                "The group {} the board.",
                "is commonly referred to as",
                "is commonly called",
            ),
            ("The team {} five people.", "is made up of", "consists of"),
            ("The teams {} five people.", "are made up of", "consist of"),
            ("The team {} five people.", "was made up of", "consisted of"),
            (
                "The teams {} five people.",
                "were made up of",
                "consisted of",
            ),
            ("We meet {}.", "on a daily basis", "daily"),
            ("We meet {}.", "on a weekly basis", "weekly"),
            ("We meet {}.", "on a monthly basis", "monthly"),
            ("We meet {}.", "on an annual basis", "annually"),
            ("We worked {} a plan.", "in the absence of", "without"),
            (
                "We waited {} the meeting.",
                "for the duration of",
                "throughout",
            ),
            ("We need help {}.", "at the present moment", "now"),
            ("We need help {}.", "at this moment in time", "now"),
            ("We saw {} people.", "a large number of", "many"),
            ("We saw {} people.", "a small number of", "a few"),
            (
                "We left {} it was raining.",
                "despite the fact that",
                "although",
            ),
        ] {
            let text = template.replace("{}", phrase);
            let mut snapshot = request(&text);
            snapshot.language_mode = Some("auto".into());
            let edits = analyze(snapshot).unwrap().suggestions;
            assert_eq!(edits.len(), 1, "{text}");
            assert_eq!(edits[0].category, "clarity", "{text}");
            assert_eq!(edits[0].original, text);
            assert_eq!(edits[0].replacements[0], template.replace("{}", concise));
        }
    }

    #[test]
    fn clarity_keeps_names_numbers_agreement_and_quoted_text() {
        for (text, expected) in [
            ("The lab is located in Paris.", "The lab is in Paris."),
            (
                "The teams were made up of 12 people.",
                "The teams consisted of 12 people.",
            ),
            (
                "We review the notes on a weekly basis.",
                "We review the notes weekly.",
            ),
            (
                "Despite the fact that we left early, we arrived late.",
                "Although we left early, we arrived late.",
            ),
            (
                "The office is located in Oslo and is also referred to as HQ.",
                "The office is in Oslo and is also called HQ.",
            ),
        ] {
            let result = analyze(request(text)).unwrap();
            let edit = result
                .suggestions
                .iter()
                .find(|s| s.category == "clarity")
                .expect(text);
            assert_eq!(
                text.replacen(&edit.original, &edit.replacements[0], 1),
                expected
            );
            assert!(
                !analyze(request(expected))
                    .unwrap()
                    .suggestions
                    .iter()
                    .any(|s| s.category == "clarity")
            );
        }
        for text in [
            "He wrote “The lab is located in Paris.”",
            "We will have the ability to edit.",
            "The lab is located, in fact, near Paris.",
            "We are located inside the station.",
        ] {
            assert!(
                !analyze(request(text))
                    .unwrap()
                    .suggestions
                    .iter()
                    .any(|s| s.category == "clarity"),
                "{text}"
            );
        }
    }

    #[test]
    fn respects_boundaries_and_preferences_in_verb_and_quantity_checks() {
        for text in [
            "I typed “I am try to built the app” as an example.",
            "She wrote 'There is two errors' here.",
            "We copied `I want to fixed the bug`.",
            "I am\ntry to read the file.",
            "I need to\nopened the file.",
            "There is\n3 problems.",
            "There is 2.5 errors per page.",
            "There are a few error messages.",
            "I look forward to meeting you.",
            "The change to fixed rates was planned.",
            "We are going to closed sessions.",
            "He has work to do.",
        ] {
            let result = analyze(request(text)).unwrap();
            assert!(
                !result.suggestions.iter().any(|s| s.category == "grammar"),
                "{text}"
            );
        }
        let mut sample = request(
            "There is two errors. I am try to fixed teh app. I have send the file. This feature do not work.",
        );
        sample.preferences = Some(CheckerPreferences {
            grammar: false,
            ..Default::default()
        });
        let result = analyze(sample).unwrap();
        assert_eq!(result.suggestions.len(), 1);
        assert_eq!(result.suggestions[0].original, "teh");
    }

    #[test]
    fn keeps_emoji_outside_clarity_and_preserves_independent_word_choices() {
        let sentence = "Please utilize the template in order to save time.";
        let prefix = "👩🏽‍💻 ";
        let result = analyze(request(&format!("{prefix}{sentence}"))).unwrap();
        assert_eq!(result.suggestions.len(), 2);
        assert_eq!(result.suggestions[0].category, "vocabulary");
        assert_eq!(result.suggestions[1].category, "clarity");
        assert_eq!(result.suggestions[1].original, "in order to");
        let result = analyze(request("👩🏽‍💻 Please read the file in order to continue.")).unwrap();
        assert_eq!(result.suggestions.len(), 1);
        assert_eq!(result.suggestions[0].start, prefix.encode_utf16().count());
        assert_eq!(
            result.suggestions[0].replacements[0],
            "Please read the file to continue."
        );
    }

    #[test]
    fn reports_clarity_spelling_and_grammar_together_in_one_sentence() {
        let result = analyze(request("We was in teh hall in order to help.")).unwrap();
        let edits: Vec<_> = result
            .suggestions
            .iter()
            .map(|item| {
                (
                    item.category,
                    item.original.as_str(),
                    item.replacements[0].as_str(),
                )
            })
            .collect();
        assert_eq!(
            edits,
            [
                ("grammar", "was", "were"),
                ("spelling", "teh", "the"),
                ("clarity", "in order to", "to")
            ]
        );
        assert!(
            result
                .suggestions
                .windows(2)
                .all(|pair| pair[0].end <= pair[1].start)
        );
    }

    #[test]
    fn document_consistency_preserves_dates_and_excludes_code_and_quoted_terms() {
        let text = concat!(
            "April 8, 2027 arrived. April 9, 2027 arrived.\n",
            "😀 Save 2027-04-11 and 2027-04-13.\n",
            "The deadline is April 15, 2027. The failure was 2027-02-30. Item ID: 2027-05-04.\n",
            "Use an email and a test email. Save the e-mail. Read “the e-mail”.\n",
            "Read “one” then “two”. Read \"three\".\n```\nWe saved 2027-04-13.\n```"
        );
        let mut snapshot = request(text);
        snapshot.consistency_only = true;
        let result = analyze(snapshot).unwrap();
        assert_eq!(
            result
                .suggestions
                .iter()
                .map(|item| (item.original.as_str(), item.replacements[0].as_str()))
                .collect::<Vec<_>>(),
            [
                ("2027-04-11", "April 11, 2027"),
                ("2027-04-13", "April 13, 2027"),
                ("e-mail", "email"),
                ("\"", "“"),
                ("\"", "”")
            ]
        );
        let utf16: Vec<_> = text.encode_utf16().collect();
        for item in result.suggestions {
            assert_eq!(
                String::from_utf16(&utf16[item.start..item.end]).unwrap(),
                item.original
            );
        }
    }

    fn communication_request(text: &str, tone: bool, impact: bool) -> Request {
        let mut snapshot = request(text);
        snapshot.preferences = Some(CheckerPreferences {
            tone,
            impact,
            ..CheckerPreferences::default()
        });
        snapshot
    }

    #[test]
    fn delivery_edit_preserves_deadline_addressee_and_follow_up() {
        let before = "Mira, send the revised quote by Friday at 3 p.m. Do not miss this deadline. The finance team needs the final numbers for its review with the client.";
        let text = format!("😀 Note. {before}");
        let result = analyze(communication_request(&text, true, true)).unwrap();
        assert_eq!(
            result
                .tones
                .iter()
                .map(|tone| tone.label)
                .collect::<Vec<_>>(),
            ["Direct", "Urgent"]
        );
        assert!(result.impact.is_none());
        let edit = result
            .suggestions
            .iter()
            .find(|item| item.category == "delivery")
            .unwrap();
        assert_eq!((edit.start, edit.end), (9, 57));
        assert_eq!(
            edit.original,
            "Mira, send the revised quote by Friday at 3 p.m."
        );
        assert_eq!(
            edit.replacements,
            ["Mira, please send the revised quote by Friday at 3 p.m."]
        );
        let disabled = analyze(communication_request(&text, false, false)).unwrap();
        assert!(disabled.tones.is_empty());
        assert!(
            disabled
                .suggestions
                .iter()
                .all(|item| item.category != "delivery")
        );
    }

    #[test]
    fn tone_abstains_without_evidence_and_obeys_the_character_window() {
        let text = "Mira, send the revised quote by Friday at 3 p.m. Do not miss this deadline.";
        for (length, expected) in [(149, 0), (150, 2), (2000, 2), (2001, 0)] {
            let pad = " Added context.".repeat(150);
            let input = format!("{text}{}.", &pad[..length - text.len() - 1]);
            let result = analyze(communication_request(&input, true, false)).unwrap();
            assert_eq!(result.tones.len(), expected, "{length} characters");
        }
        let unclear = "That could work, I suppose. The circumstances might be somewhat different when everyone sees what happened during the rest of the week and hears the update.";
        let result = analyze(communication_request(unclear, true, true)).unwrap();
        assert!(result.tones.is_empty());
        assert!(result.impact.is_none());
        assert!(
            result
                .suggestions
                .iter()
                .all(|item| item.category != "delivery")
        );
    }

    #[test]
    fn selection_detects_short_tone_cues_and_preserves_the_deadline_in_a_local_fix() {
        let text = "Send the 12 revised invoices by 3 p.m. today!";
        let mut snapshot = communication_request(text, true, true);
        snapshot.language_mode = Some("auto".into());
        snapshot.selection_tone_only = true;
        let result = analyze(snapshot).unwrap();
        assert_eq!(result.language, "en");
        assert_eq!(
            result
                .tones
                .iter()
                .map(|tone| tone.label)
                .collect::<Vec<_>>(),
            ["Direct", "Urgent"]
        );
        assert!(result.impact.is_none());
        let [edit] = result.suggestions.as_slice() else {
            panic!("expected one tone correction")
        };
        assert_eq!(edit.original, text);
        assert_eq!(
            edit.replacements,
            ["Please send the 12 revised invoices by 3 p.m. today."]
        );
    }

    #[test]
    fn selection_tone_recognizes_everyday_messages() {
        for (text, expected) in [
            ("Could you check this for me?", "Friendly"),
            ("Thanks so much!", "Appreciative"),
            ("Please find attached the updated report.", "Professional"),
            ("Send the report", "Direct"),
            ("Please respond ASAP", "Urgent"),
            ("The meeting starts tomorrow.", "Neutral"),
            ("We are meeting with the team tomorrow", "Neutral"),
            ("This is not urgent. There is no rush.", "Neutral"),
        ] {
            let mut snapshot = communication_request(text, true, false);
            snapshot.language_mode = Some("auto".into());
            snapshot.selection_tone_only = true;
            let result = analyze(snapshot).unwrap();
            assert!(
                result.tones.iter().any(|tone| tone.label == expected),
                "{text}"
            );
            assert!(result.suggestions.is_empty(), "{text}");
        }
    }

    #[test]
    fn selection_tone_distinguishes_requests_from_questions_and_negation() {
        for (text, expected) in [
            ("Please don't share confidential information.", "Neutral"),
            ("We don't have the file. Please upload it.", "Neutral"),
            (
                "Please submit your application. No fee is required.",
                "Neutral",
            ),
            ("Could we have missed the train?", "Neutral"),
            ("Could you have left your phone here?", "Neutral"),
            ("Could we have a minute to discuss this?", "Diplomatic"),
            ("Could we reschedule our call?", "Diplomatic"),
            ("Could we have ten minutes to talk?", "Diplomatic"),
            (
                "We are writing to confirm your appointment.",
                "Professional",
            ),
            (
                "We regret to inform you that the event has been cancelled.",
                "Professional",
            ),
            ("I look forward to hearing from you.", "Professional"),
            ("Stop sending me these reminders.", "Direct"),
            ("Call me tomorrow.", "Direct"),
        ] {
            let mut snapshot = communication_request(text, true, false);
            snapshot.language_mode = Some("auto".into());
            snapshot.selection_tone_only = true;
            let result = analyze(snapshot).unwrap();
            assert_eq!(
                result
                    .tones
                    .iter()
                    .map(|tone| tone.label)
                    .collect::<Vec<_>>(),
                [expected],
                "{text}"
            );
        }
    }

    #[test]
    fn selection_tone_abstains_on_weak_or_unsupported_text_and_respects_the_setting() {
        for (text, mode, enabled) in [
            ("The updated report", "auto", true),
            ("Attachment", "en", true),
            ("5827", "auto", true),
            ("Merci pour votre aide !", "auto", true),
            ("```\nPlease respond ASAP\n```", "auto", true),
            ("Send the report by Friday!", "fr", true),
            ("Send the report by Friday!", "en", false),
        ] {
            let mut snapshot = communication_request(text, enabled, false);
            snapshot.language_mode = Some(mode.into());
            snapshot.selection_tone_only = true;
            let result = analyze(snapshot).unwrap();
            assert!(
                result.tones.is_empty() && result.suggestions.is_empty(),
                "{text}"
            );
        }
    }

    #[test]
    fn buried_requests_require_opt_in_us_english_and_credible_background() {
        let background = "The venue confirmed the room and the catering team sent over the revised menu. The updated attendance figures are now in the shared worksheet.";
        let buried = format!("{background} Could you send the final headcount by Thursday?");
        let result = analyze(communication_request(&buried, true, true)).unwrap();
        assert_eq!(result.impact.unwrap().title, "Lead with the request");
        assert!(
            result
                .suggestions
                .iter()
                .all(|item| item.category != "delivery")
        );
        let clear = format!("Could you send the final headcount by Thursday? {background}");
        assert!(
            analyze(communication_request(&clear, true, true))
                .unwrap()
                .impact
                .is_none()
        );
        assert!(
            analyze(communication_request(&buried, true, false))
                .unwrap()
                .impact
                .is_none()
        );
        let mut uk = communication_request(&buried, true, true);
        uk.locale = "en-GB".into();
        assert!(analyze(uk).unwrap().impact.is_none());
        let competing = format!("Please call Mira. {buried}");
        assert!(
            analyze(communication_request(&competing, true, true))
                .unwrap()
                .impact
                .is_none()
        );
    }
}
