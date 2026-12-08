import { readFile, stat } from "node:fs/promises";
import CSL from "citeproc";

const styles = { apa: "apa.csl", mla: "modern-language-association.csl", chicago: "chicago-notes-bibliography.csl" };
const types = new Set(["book", "webpage", "article-journal"]);
const metadataFields = ["title", "publisher", "container-title", "volume", "issue", "page"];
const maxCorpus = 512 * 1024;
const stylesFile = name => readFile(new URL("./csl/" + name, import.meta.url), "utf8");
const textField = (value, limit = 256) => typeof value === "string" && value.trim().length > 0 &&
  value.length <= limit && !/[\u0000-\u001f\u007f]/u.test(value);

function itemMetadata(id, source) {
  if (!source || !types.has(source.type) || !textField(source.title))
    throw new Error("Each source needs a title and a supported CSL item type.");
  const item = { id, type: source.type, language: "en-US" };
  for (const name of metadataFields) {
    if (source[name] === undefined) continue;
    if (!textField(source[name])) throw new Error("Invalid source metadata field " + name);
    item[name] = source[name].trim();
  }
  if (source.URL !== undefined) {
    const url = new URL(source.URL);
    if (url.protocol !== "https:" || url.username || url.password || !textField(source.URL, 1024))
      throw new Error("Source links must use HTTPS.");
    item.URL = url.href;
  }
  if (source.author !== undefined) {
    if (!Array.isArray(source.author) || source.author.length > 20) throw new Error("Invalid source authors.");
    if (source.author.length) item.author = source.author.map(author => {
      if (textField(author?.literal)) return { literal: author.literal.trim() };
      if (!textField(author?.family) || (author.given !== undefined && !textField(author.given)))
        throw new Error("Use a literal organization name or a family name and optional given name.");
      return { family: author.family.trim(), ...(author.given ? { given: author.given.trim() } : {}) };
    });
  }
  if (source.issued !== undefined) {
    const date = source.issued?.["date-parts"]?.[0];
    if (!Array.isArray(date) || date.length < 1 || date.length > 3 || !date.every(Number.isInteger) ||
        date[0] < 1 || date[0] > 9999 || (date.length > 1 && (date[1] < 1 || date[1] > 12)) ||
        (date.length === 3 && (date[2] < 1 || date[2] > new Date(Date.UTC(date[0] + 400, date[1], 0)).getUTCDate())))
      throw new Error("Use CSL issued date-parts with a valid year and optional month and day.");
    item.issued = { "date-parts": [date] };
  }
  return item;
}

async function loadFormatter() {
  const [locale, ...data] = await Promise.all([stylesFile("locales-en-US.xml"), ...Object.values(styles).map(stylesFile)]);
  return item => Object.fromEntries(Object.keys(styles).map((name, index) => {
    const engine = new CSL.Engine({ retrieveLocale: code => code === "en-US" ? locale : false,
      retrieveItem: () => structuredClone(item) }, data[index], "en-US", true);
    engine.updateItems([item.id]);
    const output = format => {
      engine.setOutputFormat(format);
      const bibliography = engine.makeBibliography();
      if (!bibliography?.[1]?.[0]) throw new Error("CSL did not produce a reference.");
      return { reference: bibliography[1][0].trim(), inline: engine.makeCitationCluster([{ id: item.id }]).trim() };
    };
    return [name, { text: output("text"), html: output("html") }];
  }));
}

export async function loadSourceLibrary(file) {
  if ((await stat(file)).size > maxCorpus) throw new Error("The configured source corpus exceeds 512 KiB.");
  const bytes = await readFile(file);
  if (bytes.length > maxCorpus) throw new Error("The configured source corpus exceeds 512 KiB.");
  const input = JSON.parse(bytes.toString("utf8").replace(/^\uFEFF/, ""));
  if (!textField(input?.name) || !Array.isArray(input.sources) || input.sources.length < 1 || input.sources.length > 100)
    throw new Error("Configure a named corpus of one to 100 authorized sources.");
  const format = await loadFormatter();
  const lookup = new Map();
  for (const source of input.sources) {
    if (typeof source?.id !== "string" || !/^[a-z0-9-]{1,64}$/.test(source.id) || lookup.has(source.id) ||
        !textField(source.rights, 1024) || typeof source.text !== "string" || !source.text.trim() || source.text.length > 32000)
      throw new Error("Each corpus entry must have a unique ID, an authorization statement and at most 32,000 text units.");
    const item = itemMetadata(source.id, source.item);
    lookup.set(source.id, {
      id: source.id, title: item.title, url: item.URL ?? null, rights: source.rights, text: source.text,
      missing: [!item.author && "author", !item.issued && "date"].filter(Boolean),
      citations: format(item),
    });
  }
  const catalog = JSON.stringify({ name: input.name.trim(), sources: [...lookup.values()] });
  return { catalog, source: id => lookup.get(id) };
}
