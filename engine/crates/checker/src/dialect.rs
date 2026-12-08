#[derive(Clone, Copy, PartialEq)]
pub enum Dialect {
    Neutral = 0,
    Us = 1,
    Gb = 2,
    Ca = 4,
    Au = 8,
    In = 16,
}

impl Dialect {
    pub fn from_locale(locale: &str) -> Self {
        match locale.to_ascii_lowercase().as_str() {
            "en-us" => Self::Us,
            "en-gb" => Self::Gb,
            "en-ca" => Self::Ca,
            "en-au" => Self::Au,
            "en-in" => Self::In,
            _ => Self::Neutral,
        }
    }

    pub fn american_titles(self) -> Option<bool> {
        match self {
            Self::Us | Self::Ca => Some(true),
            Self::Gb | Self::Au => Some(false),
            _ => None,
        }
    }

    pub fn spelling(self, word: &str) -> Option<&'static str> {
        if self == Self::Neutral {
            return None;
        }
        let (american, other, use_american) = match word {
            "color" | "colour" => ("color", "colour", self == Self::Us),
            "colors" | "colours" => ("colors", "colours", self == Self::Us),
            "colored" | "coloured" => ("colored", "coloured", self == Self::Us),
            "coloring" | "colouring" => ("coloring", "colouring", self == Self::Us),
            "favor" | "favour" => ("favor", "favour", self == Self::Us),
            "favorite" | "favourite" => ("favorite", "favourite", self == Self::Us),
            "behavior" | "behaviour" => ("behavior", "behaviour", self == Self::Us),
            "labor" | "labour" => ("labor", "labour", self == Self::Us),
            "honor" | "honour" => ("honor", "honour", self == Self::Us),
            "center" | "centre" => ("center", "centre", self == Self::Us),
            "defense" | "defence" => ("defense", "defence", self == Self::Us),
            "traveled" | "travelled" => ("traveled", "travelled", self == Self::Us),
            "traveling" | "travelling" => ("traveling", "travelling", self == Self::Us),
            "aluminum" | "aluminium" => {
                ("aluminum", "aluminium", matches!(self, Self::Us | Self::Ca))
            }
            "analyze" | "analyse" => ("analyze", "analyse", matches!(self, Self::Us | Self::Ca)),
            "organize" | "organise" => {
                ("organize", "organise", matches!(self, Self::Us | Self::Ca))
            }
            "organization" | "organisation" => (
                "organization",
                "organisation",
                matches!(self, Self::Us | Self::Ca),
            ),
            "tyre" if matches!(self, Self::Us | Self::Ca) => return Some("tire"),
            "tyres" if matches!(self, Self::Us | Self::Ca) => return Some("tires"),
            "prepone" if self != Self::In => return Some("move up"),
            "preponed" if self != Self::In => return Some("moved up"),
            _ => return None,
        };
        let preferred = if use_american { american } else { other };
        (word != preferred).then_some(preferred)
    }

    pub fn local_word(self, word: &str) -> bool {
        self == Self::In
            && matches!(
                word,
                "prepone"
                    | "preponed"
                    | "prepones"
                    | "preponing"
                    | "lakh"
                    | "lakhs"
                    | "crore"
                    | "crores"
            )
    }
}
