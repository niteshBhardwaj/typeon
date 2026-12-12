import test from 'node:test';
import assert from 'node:assert/strict';
import {mkdtemp, mkdir, writeFile, rm} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {createHash} from 'node:crypto';
import {aligned, selectSample, apply, distance, evaluate, prose, run} from './evaluate.mjs';

const change = (start,original,replacement,category='grammar') =>
  ({start,end:start+original.length,original,replacements:[replacement],category});
const checker = suggestions => request => ({...request,suggestions});
const row = (text,...refs) => ({text,refs});

test('Tokenized English punctuation and contractions, including CRLF',()=>{
  const data = " I 'm here .\r\nWe do n't ( yet ) .\r\n";
  assert.deepEqual(aligned(Array(5).fill(data),2).map(r=>r.text),["I'm here.","We don't (yet)."]);
  assert.equal(prose('Meet at 3.15 p.m. !'), 'Meet at 3.15 p.m.!');
});
test('Missing, empty or misaligned references abort instead of dropping rows',()=>{
  assert.throws(()=>aligned(['one'],1));
  assert.throws(()=>aligned(['a','a','a','a','a\nb'],1));
  assert.throws(()=>aligned(Array(5).fill('a\n\nb'),3));
});
test('Offsets follow UTF-16 and distances count Unicode code points',()=>{
  assert.equal(apply('🌱 We was here .',[change(6,'was','were'),change(14,' ','')]),'🌱 We were here.');
  assert.equal(distance('🌱go','go'),1);
  assert.equal(distance('sitting','kitten'),3);
});
test('Overlap, stale text, broken surrogate pairs and empty alternatives fail closed',()=>{
  for(const edits of [[change(0,'t','a'),change(0,'t','b')],[change(2,'x','a')],
    [change(1,'\ud83c','x')],[{...change(0,'t','a'),replacements:[]}]])
    assert.throws(()=>apply('t🌱',edits));
});
test('The same sentence from a narrower edit matches any reference',()=>{
  const result = evaluate([row('I could of gone.','I could have gone.',"I could've gone.")],
    checker([change(8,'of','have')]),'auto');
  assert.equal(result.stats.newExact,1);
  assert.equal(result.stats.distanceAfter,0);
});
test('An edit to a unanimously unchanged sentence is counted separately',()=>{
  const result = evaluate([row('We were ready.',...Array(4).fill('We were ready.'))],
    checker([change(3,'were','was')]),'auto');
  assert.equal(result.stats.changedConsensusUnchanged,1);
  assert.equal(result.stats.lostExact,1);
  assert.deepEqual(result.fartherLines,[1]);
});
test('Unchanged source is a baseline and optional style rewrites are excluded',()=>{
  const {stats}=evaluate([row('Go.','Go.','Leave.')],checker([change(0,'Go','Leave','style')]),'auto');
  assert.equal(stats.exactBefore,1);
  assert.equal(stats.skippedOtherSuggestions,1);
  assert.equal(stats.consensusUnchanged,0);
  assert.equal(stats.changed,0);
});
test('Stale revisions abort the score',()=>{
  assert.throws(()=>evaluate([row('Hey','Hey')],r=>({...r,revision:0,suggestions:[]}),'auto'),/Line 1/);
});
test('Entire file path, two modes, hashes and aggregate-only report with a test adapter',async t=>{
  const root=await mkdtemp(join(tmpdir(),'typeon-evaluation-'));
  t.after(()=>rm(root,{recursive:true,force:true}));
  const adapter=join(root,'apps/word'), wasm=join(root,'engine/target/wasm32-unknown-unknown/release');
  await mkdir(adapter,{recursive:true});
  await mkdir(wasm,{recursive:true});
  await writeFile(join(wasm,'writing_engine.wasm'), Buffer.from([0,97,115,109,1,0,0,0]));
  await writeFile(join(adapter,'checker.mjs'),`
    export async function openChecker(bytes) {
      await WebAssembly.instantiate(bytes);
      return request=>({...request,suggestions: request.languageMode==='auto' ?
        [{category:'spelling',start:0,end:3,original:'Teh',replacements:['The']}] : []});
    }`);
  for(const ext of ['src','ref0','ref1','ref2','ref3'])
    await writeFile(join(root,'test.'+ext),((ext==='src'?'Teh':'The')+' private phrase .\n').repeat(747));
  const report=await run(root,root,'test');
  assert.equal(report.auto.stats.newExact,747);
  assert.equal(report.defaultEnUS.stats.changed,0);
  assert.match(report.engineSha256,/^[0-9a-f]{64}$/);
  assert.equal(Object.keys(report.datasetSha256).length,5);
  assert(!JSON.stringify(report).includes('private phrase'));
});

test('Sample line numbers are 1-based and split or reference drift stops the run',()=>{
  const rows=[row('First','A','B','C','D'),row('Second','E','F','G','H')];
  const expected=[row('Second','E','F')];
  const sample={referenceCount:2,lines:[2],normalizedSha256:createHash('sha256').update(JSON.stringify(expected)).digest('hex')};
  assert.deepEqual(selectSample(rows,sample),expected);
  for(const lines of [[0],[1],[2,2],[3]]) assert.throws(()=>selectSample(rows,{...sample,lines}));
  rows[1].refs.reverse();
  assert.throws(()=>selectSample(rows,sample),/differs/);
});
