export const MAX_BODY_UNITS = 32768;
export const MAX_BODY_PARAGRAPHS = 40;
export const MAX_PARAGRAPH_UNITS = 4096;
export const MIN_WORDS = 100;
const MAX_WORDS = 200;
const wordSegmenter = new Intl.Segmenter("en", { granularity: "word" });

function signalLabel(score) {
  if (!Number.isFinite(score) || score < 0 || score > 1) throw new Error("The detector returned an invalid score.");
  if (score >= 0.90) return "stronger";
  if (score <= 0.20) return "weaker";
  return "uncertain";
}

export async function estimateText(paragraphs, model, cancelled = () => false) {
  const windows = { stronger: 0, weaker: 0, uncertain: 0 };
  const omittedWords = { short: 0, language: 0, tokenLimit: 0 };
  let totalWords = 0;
  let assessedWords = 0;
  let assessedParagraphs = 0;
  for (const paragraph of paragraphs) {
    const words = Array.from(wordSegmenter.segment(paragraph)).filter(part => part.isWordLike);
    const count = words.length;
    totalWords += count;
    if (count < MIN_WORDS) {
      omittedWords.short += count;
      continue;
    }
    const windowCount = Math.ceil(count / MAX_WORDS);
    let assessed = false;
    for (let index = 0; index < windowCount; index++) {
      if (cancelled()) return null;
      const from = Math.floor(count * index / windowCount);
      const to = Math.floor(count * (index + 1) / windowCount);
      const passage = paragraph.slice(from ? words[from].index : 0, words[to]?.index);
      if (!model.isEnglish(passage)) {
        omittedWords.language += to - from;
        continue;
      }
      const score = await model.score(passage);
      if (cancelled()) return null;
      if (score === null) {
        omittedWords.tokenLimit += to - from;
        continue;
      }
      windows[signalLabel(score)]++;
      assessedWords += to - from;
      assessed = true;
    }
    if (assessed) assessedParagraphs++;
  }
  const label = !assessedWords ? "abstained" : windows.stronger && windows.weaker ? "mixed" :
    windows.stronger ? "stronger" : windows.uncertain ? "uncertain" : "weaker";
  return { label, assessedWords, totalWords, assessedParagraphs, windows, omittedWords };
}

export function validParagraphs(paragraphs) {
  return Array.isArray(paragraphs) && paragraphs.length <= MAX_BODY_PARAGRAPHS &&
    paragraphs.every(text => typeof text === "string" && text.length <= MAX_PARAGRAPH_UNITS) &&
    paragraphs.reduce((total, text) => total + text.length, 0) <= MAX_BODY_UNITS;
}
