export const reportLabels = Object.freeze({
  preexisting: "Existing text · origin unknown",
  unobserved: "Tracking gap · origin unknown",
  pause: "Tracking paused · origin unknown",
  resume: "Tracking resumed",
  stop: "Tracking stopped",
  proofreading: "TypeOn proofreading edit",
  generative: "TypeOn generative edit",
  unknown: "Word change · origin unknown",
});

const countKeys = ["proofreading", "generative", "unknown"];
const gapKinds = new Set(["preexisting", "unobserved", "pause"]);
const maxEvents = 200;

export function createReport(history, limit, includeReplay) {
  const entries = history.entries.slice(-limit).filter(entry => Object.hasOwn(reportLabels, entry?.kind));
  const events = entries.map(({ kind, at }) => ({ kind, at }));
  return {
    version: 1,
    count: events.length,
    counts: countOrigins(events),
    hasGaps: history.interrupted === true || history.phase === "paused" || events.some(event => gapKinds.has(event.kind)),
    truncated: history.truncated === true || history.entries.length > limit,
    replay: includeReplay ? events : null,
  };
}

function countOrigins(events) {
  const counts = { proofreading: 0, generative: 0, unknown: 0 };
  for (const { kind } of events) if (Object.hasOwn(counts, kind)) counts[kind]++;
  return counts;
}

export function validateReport(input) {
  if (input?.version !== 1 || !Number.isInteger(input.count) || input.count < 1 || input.count > maxEvents ||
      typeof input.hasGaps !== "boolean" || typeof input.truncated !== "boolean") return null;
  const counts = Object.fromEntries(countKeys.map(key => [key, input.counts?.[key]]));
  if (Object.values(counts).some(count => !Number.isInteger(count) || count < 0 || count > input.count) ||
      Object.values(counts).reduce((sum, count) => sum + count, 0) > input.count) return null;
  let replay = null;
  if (input.replay !== null) {
    if (!Array.isArray(input.replay) || input.replay.length !== input.count || input.replay.some(event =>
      !Object.hasOwn(reportLabels, event?.kind) || typeof event.at !== "string" ||
      !/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,3})?Z$/.test(event.at) || !Number.isFinite(Date.parse(event.at)))) return null;
    replay = input.replay.map(({ kind, at }) => ({ kind, at }));
    const observed = countOrigins(replay);
    if (countKeys.some(key => counts[key] !== observed[key]) ||
        (!input.hasGaps && replay.some(event => gapKinds.has(event.kind)))) return null;
  }
  return { version: 1, count: input.count, counts, hasGaps: input.hasGaps, truncated: input.truncated, replay };
}

export function canvasAssignment(value) {
  try {
    const url = new URL(value);
    if (url.protocol !== "https:" || url.username || url.password ||
        !/^\/courses\/\d+\/assignments\/\d+\/?$/.test(url.pathname)) return null;
    return url.origin + url.pathname.replace(/\/$/, "");
  } catch {
    return null;
  }
}
