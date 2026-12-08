use std::ops::Range;

use crate::{
    Edit,
    text::{horizontal, preserve_case},
};

const MONTHS: &[&str] = &[
    "January",
    "February",
    "March",
    "April",
    "May",
    "June",
    "July",
    "August",
    "September",
    "October",
    "November",
    "December",
];

struct Usage {
    first_style: bool,
    changes: Vec<(Range<usize>, String)>,
}

pub fn check(text: &str) -> Vec<Edit> {
    if text.encode_utf16().count() > 32_768 {
        return Vec::new();
    }
    let mut dates = Vec::new();
    let mut quotes = Vec::new();
    let mut email = Vec::new();
    let mut offset = 0;
    let mut in_fence = false;
    for line in text.split_inclusive(['\r', '\n']) {
        if line.trim_start().starts_with("```") {
            in_fence = !in_fence;
        } else if !in_fence && !line.contains('`') {
            let protected = quote_pairs(line, offset, &mut quotes);
            if !line.contains(" '") && !line.contains('‘') && !line.trim_start().starts_with('\'')
            {
                check_prose(line, offset, &protected, &mut dates, &mut email);
            }
        }
        offset += line.len();
    }
    let mut edits = Vec::new();
    add_edits(
        dates,
        "consistency.date-style",
        "Use the date format most common in the reviewed text. The date itself stays the same.",
        &mut edits,
    );
    add_edits(
        quotes,
        "consistency.quotation-marks",
        "Use the quotation marks most common in the reviewed text.",
        &mut edits,
    );
    add_edits(
        email,
        "consistency.email-hyphenation",
        "Use the email spelling most common in the reviewed text.",
        &mut edits,
    );
    edits
}

fn add_edits(usages: Vec<Usage>, rule: &'static str, reason: &'static str, edits: &mut Vec<Edit>) {
    let Some(first) = usages.first() else { return };
    let count = usages.iter().filter(|usage| usage.first_style).count();
    let preferred = match count.cmp(&(usages.len() - count)) {
        std::cmp::Ordering::Equal => first.first_style,
        std::cmp::Ordering::Greater => true,
        std::cmp::Ordering::Less => false,
    };
    for usage in usages
        .into_iter()
        .filter(|usage| usage.first_style != preferred)
    {
        for (range, replacement) in usage.changes {
            edits.push(Edit::one(range, rule, "consistency", replacement, reason));
        }
    }
}

fn quote_pairs(line: &str, offset: usize, usages: &mut Vec<Usage>) -> Vec<Range<usize>> {
    let mut protected = Vec::new();
    let mut opening = None;
    for (index, mark) in line
        .char_indices()
        .filter(|(_, ch)| matches!(ch, '"' | '“' | '”'))
    {
        let end = index + mark.len_utf8();
        let before = line[..index].chars().next_back();
        let after = line[end..].chars().next();
        if let Some((start, opener)) = opening {
            if matches!((opener, mark), ('"', '"') | ('“', '”'))
                && before.is_some_and(|ch| !ch.is_whitespace())
                && after.is_none_or(|ch| ch.is_whitespace() || ",.!?;:)]}—".contains(ch))
            {
                let inside = &line[start + opener.len_utf8()..index];
                if inside.chars().any(char::is_alphabetic) && !inside.contains(['"', '“', '”'])
                {
                    let (left, right) = if mark == '"' {
                        ("“", "”")
                    } else {
                        ("\"", "\"")
                    };
                    usages.push(Usage {
                        first_style: mark == '”',
                        changes: vec![
                            (
                                offset + start..offset + start + opener.len_utf8(),
                                left.into(),
                            ),
                            (offset + index..offset + end, right.into()),
                        ],
                    });
                }
                protected.push(start..end);
                opening = None;
                continue;
            }
        } else if mark != '”'
            && before.is_none_or(|ch| ch.is_whitespace() || "([{—".contains(ch))
            && after.is_some_and(|ch| ch.is_alphanumeric())
        {
            opening = Some((index, mark));
        }
    }
    if let Some((start, _)) = opening {
        protected.push(start..line.len());
    }
    protected
}

fn check_prose(
    line: &str,
    offset: usize,
    protected: &[Range<usize>],
    dates: &mut Vec<Usage>,
    email: &mut Vec<Usage>,
) {
    let mut position = 0;
    let mut tokens = Vec::new();
    for part in line.split_inclusive(char::is_whitespace) {
        let bare = part.trim_end().trim_start_matches(|ch| "([".contains(ch));
        let start = position + part.trim_end().len() - bare.len();
        position += part.len();
        let token = bare.trim_end_matches(|ch| ".!?:;)]".contains(ch));
        if !token.is_empty() {
            tokens.push((start, token));
        }
    }
    for (index, &(start, token)) in tokens.iter().enumerate() {
        let end = start + token.len();
        if covered(start, end, protected) {
            continue;
        }
        let word = token.trim_end_matches(',');
        let lower = word.to_ascii_lowercase();
        if let Some(other) = match lower.as_str() {
            "email" => Some("e-mail"),
            "emails" => Some("e-mails"),
            "e-mail" => Some("email"),
            "e-mails" => Some("emails"),
            _ => None,
        }
        .filter(|_| word == lower || (start == 0 && word == crate::text::capitalize(&lower)))
        {
            email.push(Usage {
                first_style: !word.contains('-'),
                changes: vec![(
                    offset + start..offset + start + word.len(),
                    preserve_case(word, other),
                )],
            });
        }

        if index.checked_sub(1).is_some_and(|previous| {
            matches!(
                tokens[previous]
                    .1
                    .trim_end_matches(',')
                    .to_ascii_lowercase()
                    .as_str(),
                "id" | "serial" | "sku" | "version" | "code"
            )
        }) {
            continue;
        }
        if let Some((year, month, day)) = iso_date(word) {
            dates.push(Usage {
                first_style: true,
                changes: vec![(
                    offset + start..offset + start + word.len(),
                    format!("{} {day}, {year}", MONTHS[month as usize - 1]),
                )],
            });
        } else if let (Some(month), Some(&(day_start, day)), Some(&(year_start, year))) = (
            MONTHS.iter().position(|&name| name == token),
            tokens.get(index + 1),
            tokens.get(index + 2),
        ) {
            let year = year.trim_end_matches(',');
            let day_end = day_start + day.len();
            let date_end = year_start + year.len();
            if horizontal(&line[end..day_start])
                && horizontal(&line[day_end..year_start])
                && !covered(start, date_end, protected)
            {
                if let Some((year, month, day)) =
                    numeric_date(year, month as u32 + 1, day.strip_suffix(',').unwrap_or(""))
                {
                    dates.push(Usage {
                        first_style: false,
                        changes: vec![(
                            offset + start..offset + date_end,
                            format!("{year:04}-{month:02}-{day:02}"),
                        )],
                    });
                }
            }
        }
    }
}

fn covered(start: usize, end: usize, protected: &[Range<usize>]) -> bool {
    protected
        .iter()
        .any(|range| start < range.end && range.start < end)
}

fn iso_date(word: &str) -> Option<(u32, u32, u32)> {
    let [year, month, day] = word.split('-').collect::<Vec<_>>().try_into().ok()?;
    if month.len() != 2 || day.len() != 2 || !month.bytes().all(|byte| byte.is_ascii_digit()) {
        return None;
    }
    numeric_date(year, month.parse().ok()?, day)
}

fn numeric_date(year: &str, month: u32, day: &str) -> Option<(u32, u32, u32)> {
    if year.len() != 4
        || !(1..=2).contains(&day.len())
        || !year
            .bytes()
            .chain(day.bytes())
            .all(|byte| byte.is_ascii_digit())
    {
        return None;
    }
    let year: u32 = year.parse().ok()?;
    let day: u32 = day.parse().ok()?;
    let days = match month {
        2 if year.is_multiple_of(400) || year.is_multiple_of(4) && !year.is_multiple_of(100) => 29,
        2 => 28,
        4 | 6 | 9 | 11 => 30,
        1 | 3 | 5 | 7 | 8 | 10 | 12 => 31,
        _ => return None,
    };
    (year >= 1000 && (1..=days).contains(&day)).then_some((year, month, day))
}
