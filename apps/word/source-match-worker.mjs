import { matchSources } from "./source-matches.mjs";

self.onmessage = ({ data: { paragraphs, sources } }) => self.postMessage(matchSources(paragraphs, sources));
