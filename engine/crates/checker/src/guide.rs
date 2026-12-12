use std::ops::Range;

use serde::{Deserialize, Serialize};

use crate::{Suggestion, delivery::ToneFinding, language::Passage, text};

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct OrganizationGuide {
    organization: String,
    group: String,
    version: u64,
    pack: GuidePack,
}

#[derive(Deserialize)]
struct GuidePack {
    rules: Vec<Rule>,
    brand: Option<Brand>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Rule {
    id: String,
    term: String,
    replacement: String,
    locale: String,
    match_case: bool,
    priority: u8,
    explanation: String,
}

#[derive(Deserialize)]
struct Brand {
    name: String,
    preferred: Vec<String>,
    discouraged: Vec<String>,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub struct GuideResult {
    organization: String,
    group: String,
    version: u64,
    #[serde(skip_serializing_if = "Option::is_none")]
    brand_tone: Option<BrandTone>,
}

#[derive(Serialize)]
struct BrandTone {
    profile: String,
    outcome: &'static str,
    preferred: Vec<&'static str>,
    discouraged: Vec<&'static str>,
}

impl OrganizationGuide {
    pub(crate) fn has_brand(&self) -> bool {
        self.pack.brand.is_some()
    }

    pub(crate) fn apply(
        self,
        input: &str,
        locale: &str,
        passages: &[Passage],
        suggestions: &mut Vec<Suggestion>,
        tones: Option<&[ToneFinding]>,
    ) -> GuideResult {
        // A mixed-language document can have many short passages. Tokenize
        // each rule once, and skip passages with no applicable terminology.
        let patterns: Vec<_> = self
            .pack
            .rules
            .iter()
            .take(64)
            .map(|rule| (rule, text::words(&rule.term)))
            .filter(|(_, pattern)| (1..=5).contains(&pattern.len()))
            .collect();
        let mut candidates: Vec<(Range<usize>, &Rule)> = Vec::new();
        for passage in passages {
            let Some(language) = passage.language else {
                continue;
            };
            let slice = &input[passage.range.clone()];
            let tag = language.tag();
            let mut tokens = None;
            for (rule, pattern) in &patterns {
                if rule.locale != tag
                    && !(tag == "en" && rule.locale.starts_with("en-") && rule.locale == locale)
                {
                    continue;
                }
                let words = tokens.get_or_insert_with(|| text::words(slice));
                for window in words.windows(pattern.len()) {
                    let matches = window.iter().zip(pattern).all(|(actual, expected)| {
                        if rule.match_case {
                            actual.text == expected.text
                        } else {
                            actual.lower == expected.lower
                        }
                    });
                    if !matches
                        || !window
                            .windows(2)
                            .all(|pair| text::horizontal(&slice[pair[0].end..pair[1].start]))
                    {
                        continue;
                    }
                    let end = window.last().unwrap().end;
                    if slice[window[0].start..end] != rule.replacement {
                        candidates.push((
                            passage.range.start + window[0].start..passage.range.start + end,
                            *rule,
                        ));
                    }
                }
            }
        }
        let mut selected: Vec<(Range<usize>, &Rule)> = Vec::new();
        candidates.sort_by(|(a, left), (b, right)| {
            right
                .priority
                .cmp(&left.priority)
                .then_with(|| b.len().cmp(&a.len()))
                .then_with(|| a.start.cmp(&b.start))
                .then_with(|| left.id.cmp(&right.id))
        });
        for (range, rule) in candidates {
            // Resolve priority in byte coordinates. Accepted ranges stay
            // disjoint, so only the first one ending after this start can clash.
            let at = selected.partition_point(|(prior, _)| prior.end <= range.start);
            if selected
                .get(at)
                .is_some_and(|(next, _)| next.start < range.end)
            {
                continue;
            }
            selected.insert(at, (range, rule));
            if selected.len() == 128 {
                break;
            }
        }
        // Convert only the winning terms, walking the UTF-8 input once.
        let mut terms = Vec::with_capacity(selected.len());
        let (mut previous_byte, mut previous_offset) = (0, 0);
        for (range, rule) in selected {
            let original = &input[range.clone()];
            let start = previous_offset + input[previous_byte..range.start].encode_utf16().count();
            let end = start + original.encode_utf16().count();
            previous_byte = range.end;
            previous_offset = end;
            terms.push(Suggestion {
                occurrence_id: format!(
                    "guide:{}:{}:{}:{}:{start}",
                    self.organization, self.group, self.version, rule.id
                ),
                rule_id: "organization.preferred-term",
                category: "style",
                source: "organization",
                start,
                end,
                original: original.to_owned(),
                replacements: vec![rule.replacement.clone()],
                explanation: rule.explanation.clone().into(),
            });
        }
        if !terms.is_empty() {
            suggestions.retain(|item| {
                let at = terms.partition_point(|team| team.end <= item.start);
                terms.get(at).is_none_or(|team| team.start >= item.end)
            });
            suggestions.extend(terms);
            suggestions.sort_by_key(|item| item.start);
        }
        let brand_tone = self
            .pack
            .brand
            .zip(tones)
            .map(|(brand, tones)| brand.compare(tones));
        GuideResult {
            organization: self.organization,
            group: self.group,
            version: self.version,
            brand_tone,
        }
    }
}

impl Brand {
    fn compare(self, tones: &[ToneFinding]) -> BrandTone {
        let (preferred, discouraged): (Vec<_>, Vec<_>) = (
            tones
                .iter()
                .filter(|tone| self.preferred.iter().any(|label| label == tone.label))
                .map(|tone| tone.label)
                .collect(),
            tones
                .iter()
                .filter(|tone| self.discouraged.iter().any(|label| label == tone.label))
                .map(|tone| tone.label)
                .collect(),
        );
        let outcome = if !discouraged.is_empty() {
            "discouraged"
        } else if !preferred.is_empty() {
            "aligned"
        } else {
            "uncertain"
        };
        BrandTone {
            profile: self.name,
            outcome,
            preferred,
            discouraged,
        }
    }
}
