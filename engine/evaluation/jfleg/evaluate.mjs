import { readFile, writeFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { parseArgs } from 'node:util';

const hash = bytes => createHash('sha256').update(bytes).digest('hex');
const required = (condition, message) => { if (!condition) throw new Error(message); };
const categories = ['spelling', 'grammar', 'punctuation'];
const bisectsPair = (s, i) => /[\uD800-\uDBFF]/u.test(s[i-1] ?? '') && /[\uDC00-\uDFFF]/u.test(s[i] ?? '');

// Only remove spacing introduced by typical tokenized punctuation and contractions.
// Use the same transformation for input and every reference, never for the prediction.
export function prose(line) {
  return line.trim().replace(/\s+/gu, ' ')
    .replace(/ +([.,!?:;%\)\]\}])/gu, '$1')
    .replace(/([\(\[\{]) +/gu, '$1')
    .replace(/ +(n['’]t|['’](?:re|ve|s|d|ll|m))\b/giu, '$1');
}

export function aligned(columns, count) {
  required(columns.length === 5, 'Expected source and four references.');
  const rows = columns.map(data => {
    const lines = data.replace(/^\uFEFF/u,'').replace(/\r\n?/gu,'\n').split('\n');
    if (lines.at(-1) === '') lines.pop();
    required(lines.length === count, 'Unexpected number of lines. Check split and file alignment.');
    return lines;
  });
  return rows[0].map((_, index) => {
    const [text, ...refs] = rows.map(lines => prose(lines[index]));
    required(text && refs.every(Boolean), 'Empty input or reference at line ' + (index+1));
    return {text, refs};
  });
}

export function apply(text, edits) {
  required(Array.isArray(edits), 'Missing suggestions.');
  let out = '', prev = 0;
  for (const {start, end, original, replacements} of edits) {
    required(Number.isSafeInteger(start) && Number.isSafeInteger(end) &&
      prev <= start && start < end && end <= text.length &&
      !bisectsPair(text,start) && !bisectsPair(text,end) &&
      text.slice(start,end) === original && Array.isArray(replacements) &&
      typeof replacements[0] === 'string' && replacements[0].isWellFormed(),
      'Invalid, stale, overlapping or unsorted edit.');
    out += text.slice(prev,start) + replacements[0];
    prev = end;
  }
  return out + text.slice(prev);
}

// Sentence-level code-point Levenshtein distance. Two rows, no quadratic matrix.
export function distance(left,right) {
  if (left === right) return 0;
  const a = [...left], b = [...right];
  let prev = Uint32Array.from({length:b.length+1}, (_,i)=>i);
  let next = new Uint32Array(prev.length);
  for (let i=1; i<=a.length; i++) {
    next[0] = i;
    for (let j=1; j<=b.length; j++)
      next[j] = Math.min(prev[j]+1, next[j-1]+1, prev[j-1]+Number(a[i-1]!==b[j-1]));
    [prev,next] = [next,prev];
  }
  return prev[b.length];
}

export function evaluate(rows, check, mode) {
  const stats = {sentences:rows.length, exactBefore:0, exactAfter:0, newExact:0, lostExact:0,
    consensusUnchanged:0, changedConsensusUnchanged:0, changed:0,
    closer:0, farther:0, changedAtEqualDistance:0, distanceBefore:0, distanceAfter:0,
    applied:{spelling:0,grammar:0,punctuation:0}, skippedOtherSuggestions:0};
  const fartherLines = [];
  for (const [index, {text, refs}] of rows.entries()) {
    const request = {schemaVersion:1, editorId:'external-evaluation', paragraphId:String(index+1),
      revision:index+1, locale:'en-US', preferencesVersion:1, text};
    if (mode === 'auto') request.languageMode = 'auto';
    try {
      const response = check(request);
      required(['schemaVersion','editorId','paragraphId','revision','preferencesVersion']
        .every(key => response?.[key] === request[key]), 'Stale or mismatched checker response.');
      required(Array.isArray(response.suggestions), 'Missing suggestions.');
      const edits = response.suggestions.filter(e=>categories.includes(e.category));
      stats.skippedOtherSuggestions += response.suggestions.length - edits.length;
      const output = apply(text, edits);
      for (const edit of edits) stats.applied[edit.category]++;
      const unique = [...new Set(refs)];
      const nearest = x => Math.min(...unique.map(ref => distance(x,ref)));
      const before = nearest(text);
      const after = output === text ? before : nearest(output);
      stats.distanceBefore += before;
      stats.distanceAfter += after;
      if (!before) stats.exactBefore++;
      if (!after) stats.exactAfter++;
      if (before && !after) stats.newExact++;
      if (!before && after) stats.lostExact++;
      if (unique.length === 1 && !before) {
        stats.consensusUnchanged++;
        if (output !== text) stats.changedConsensusUnchanged++;
      }
      if (output !== text) {
        stats.changed++;
        if (after < before) stats.closer++;
        else if (after > before) { stats.farther++; fartherLines.push(index+1); }
        else stats.changedAtEqualDistance++;
      }
    } catch (error) {
      throw new Error('Line '+(index+1)+' ('+mode+'): '+error.message);
    }
  }
  return {stats, fartherLines};
}

export function selectSample(rows, sample) {
  required(sample && [2,4].includes(sample.referenceCount) &&
    Array.isArray(sample.lines) && sample.lines.length &&
    new Set(sample.lines).size === sample.lines.length, 'Invalid sample definition.');
  const subset = sample.lines.map(line => {
    required(Number.isInteger(line) && line > 0 && line <= rows.length, 'Invalid sample line.');
    const {text,refs} = rows[line-1];
    return {text,refs:refs.slice(0,sample.referenceCount)};
  });
  required(hash(JSON.stringify(subset)) === sample.normalizedSha256,
    'Sample content differs. Check source version, alignment and reference order.');
  return subset;
}

export async function run(root, directory, split, sampleName) {
  required(['dev','test'].includes(split), 'Use dev or test as the split.');
  const engine = join(root,'engine/target/wasm32-unknown-unknown/release/writing_engine.wasm');
  const adapter = join(root,'apps/word/checker.mjs');
  const [wasm, source] = await Promise.all([readFile(engine), readFile(adapter)]);
  const names = ['src','ref0','ref1','ref2','ref3'].map(s => split+'.'+s);
  const files = await Promise.all(names.map(name=>readFile(join(directory,name))));
  const rows = aligned(files.map(bytes=>new TextDecoder('utf-8',{fatal:true}).decode(bytes)), split==='test'?747:754);
  let sample;
  if (sampleName !== undefined) {
    required(split === 'dev' && ['diagnostic','unseen'].includes(sampleName),
      'Choose diagnostic or unseen with the dev split.');
    const definitions = JSON.parse(await readFile(new URL('./development-samples.json',import.meta.url),'utf8'));
    sample = definitions[sampleName];
  }
  const input = sample ? selectSample(rows,sample) : rows;
  const {openChecker} = await import(pathToFileURL(adapter).href);
  const report = {format:1, split, engineSha256:hash(wasm), adapterSha256:hash(source),
    datasetSha256:Object.fromEntries(names.map((name,i)=>[name,hash(files[i])])),
    scoring:'Nearest-reference code-point edit distance and exact sentences. Top correctness suggestions only. Not GLEU.'};
  report.referenceCount = sample?.referenceCount ?? 4;
  if (sample) report.sample = {name:sampleName, normalizedSha256:sample.normalizedSha256};
  for (const mode of ['auto','defaultEnUS']) {
    report[mode] = evaluate(input,await openChecker(wasm),mode);
    if (sample) report[mode].fartherLines = report[mode].fartherLines.map(n=>sample.lines[n-1]);
  }
  return report;
}

if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href) {
  try {
    const {values} = parseArgs({options:{
      root:{type:'string',default:'.'},data:{type:'string'},split:{type:'string',default:'dev'},
      out:{type:'string'},sample:{type:'string'},help:{type:'boolean'},
    }});
    if (values.help || !values.data) {
      console.log('node evaluate.mjs --root <TypeOn> --data <split-directory> [--split dev|test] [--sample diagnostic|unseen] [--out new-report.json]');
      if (!values.help) process.exitCode=2;
    } else {
      const report = await run(resolve(values.root),resolve(values.data),values.split,values.sample);
      const json = JSON.stringify(report,null,2)+'\n';
      if (values.out) await writeFile(values.out,json,{flag:'wx'});
      console.log(json);
    }
  } catch (error) {
    console.error('Evaluation stopped. '+error.message);
    process.exitCode=1;
  }
}
