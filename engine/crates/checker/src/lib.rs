use language::Language;
use serde::{Deserialize, Serialize};
use std::borrow::Cow;
use std::ops::Range;

mod consistency;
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
        vec![language::Passage {
            range: 0..text.len(),
            language: Language::from_tag(mode),
        }]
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
            false,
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
    if preferences.grammar {
        grammar::check(text, &words, dialect, &mut edits);
    }
    if preferences.punctuation {
        punctuation::check(text, &words, dialect, &mut edits);
    }
    if preferences.spelling {
        spelling::check(&words, dialect, &preferences.personal_words, &mut edits);
    }
    // Prefer specific correctness fixes over a rewrite that covers the same text.
    let style_edits = delivery_edits
        .into_iter()
        .chain(style::check(text, &words, &edits));
    edits.extend(
        style_edits
            .into_iter()
            .filter(|edit| {
                !edits.iter().any(|other| {
                    edit.range.start < other.range.end && other.range.start < edit.range.end
                })
            })
            .collect::<Vec<_>>(),
    );
    edits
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
