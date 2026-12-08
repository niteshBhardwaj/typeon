const seedSize = 8;
const maximumMatches = 20;
const maximumCandidates = 40_000;
const tokenPattern = /[\p{L}\p{M}\p{N}]+(?:['’][\p{L}\p{M}\p{N}]+)*/gu;

function tokenize(text, offset = 0) {
  return Array.from(text.matchAll(tokenPattern), match => {
    const [word] = match;
    const start = match.index + offset;
    return { word: word.normalize("NFKC").replaceAll("’", "'").toLowerCase(), start, end: start + word.length };
  });
}

function seed(tokens, offset) {
  return tokens.slice(offset, offset + seedSize).map(token => token.word).join(" ");
}

export function matchSources(paragraphs, sources) {
  const index = new Map();
  for (const { id, text } of sources) {
    const tokens = tokenize(text);
    for (let start = 0; start <= tokens.length - seedSize; start++) {
      const key = seed(tokens, start);
      let bucket = index.get(key);
      if (!bucket) index.set(key, bucket = { candidates: [], truncated: false });
      if (bucket.candidates.length < 64) bucket.candidates.push({ id, tokens, start });
      else bucket.truncated = true;
    }
  }

  const matches = [];
  let truncated = false;
  let compared = 0;
  for (const { id, text, deleted } of paragraphs) {
    const segments = deleted ? [tokenize(text.slice(0, deleted.start)), tokenize(text.slice(deleted.end), deleted.end)] :
      [tokenize(text)];
    for (const tokens of segments) {
      for (let start = 0; start <= tokens.length - seedSize; start++) {
        const bucket = index.get(seed(tokens, start));
        if (!bucket) continue;
        truncated ||= bucket.truncated;
        for (const source of bucket.candidates) {
          if (++compared > maximumCandidates) return { matches, truncated: true };
          if (start > 0 && source.start > 0 && tokens[start - 1].word === source.tokens[source.start - 1].word) continue;
          let length = seedSize;
          while (start + length < tokens.length && source.start + length < source.tokens.length &&
                 tokens[start + length].word === source.tokens[source.start + length].word) length++;
          if (matches.length === maximumMatches) return { matches, truncated: true };
          matches.push({ paragraphId: id, sourceId: source.id, start: tokens[start].start,
            end: tokens[start + length - 1].end, sourceStart: source.tokens[source.start].start,
            sourceEnd: source.tokens[source.start + length - 1].end });
        }
      }
    }
  }
  return { matches, truncated };
}

export class SourceScan {
  #active;

  constructor(capture, load, match) {
    this.capture = capture;
    this.load = load;
    this.match = match;
  }

  get running() { return Boolean(this.#active); }

  cancel() {
    const active = this.#active;
    this.#active = undefined;
    active?.abort();
  }

  async scan(onPhase) {
    this.cancel();
    const active = this.#active = new AbortController();
    const { signal } = active;
    const current = () => this.#active === active;
    try {
      onPhase("Reading the Word document…");
      const scope = await this.capture(current);
      if (!current()) return null;
      if (!scope) throw new Error("Word text is unavailable.");
      onPhase("Loading authorized sources…");
      const corpus = await this.load(signal);
      if (!current()) return null;
      onPhase("Matching passages…");
      const result = await this.match(scope.paragraphs, corpus.sources.map(({ id, text }) => ({ id, text })), signal);
      if (!current()) return null;
      return { scope, corpus, ...result };
    } catch (error) {
      if (current()) throw error;
      return null;
    } finally {
      if (current()) this.#active = undefined;
    }
  }
}
