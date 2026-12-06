'use strict';
// Executes the shipped script against a synthetic DOM/transport. Browser layout and
// real issuer CORS remain separate acceptance layers.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const crypto = require('node:crypto');
const source = fs.readFileSync('src/Orchestrix.Worker/Management/TeamPortal.cs', 'utf8');
function literal(name) {
  return source.split('public const string '+name+' = """\n')[1].split('\n        """;')[0]
    .split('\n').map(line=>line.startsWith('        ')?line.slice(8):line).join('\n');
}
class Element {
  constructor(id=''){this.id=id;this.value='';this.textContent='';this.children=[];this.disabled=false;this.checked=false;this.listeners={};this.dataset={};}
  replaceChildren(...values){this.children=values;}
  append(...values){this.children.push(...values);}
  addEventListener(name, callback){this.listeners[name]=callback;}
  querySelectorAll(){return this.children.filter(child=>child.tag==='textarea');}
  querySelector(){return this.querySelectorAll()[0]??null;}
  setAttribute(name,value){this[name]=value;}
  focus(){}
}
const elements=new Map();
const document={getElementById(id){if(!elements.has(id))elements.set(id,new Element(id));return elements.get(id);},createElement(tag){const el=new Element();el.tag=tag;return el;}};
const requests=[];
let responder=async()=>({response:{ok:true,status:200,body:null},body:'null'});
const context=vm.createContext({document,URL,URLSearchParams,TextEncoder,TextDecoder,Uint8Array,AbortSignal,crypto:crypto.webcrypto,
  btoa:value=>Buffer.from(value,'binary').toString('base64'),setTimeout,clearTimeout,
  location:{origin:'https://management.invalid'},window:{addEventListener(){},removeEventListener(){}},confirm:()=>true,
  fetch:async(url,options)=>{requests.push({url,options});return await responder(url,options);}});
vm.runInContext(literal('Script'),context);
const run=code=>vm.runInContext(code,context);
const workspace='12345678-1234-1234-1234-123456789abc';
function session(){context.syntheticBearer=crypto.randomBytes(20).toString('hex');run(`bearer=syntheticBearer;workspace='${workspace}';`);}
function response(status, value){const payload=JSON.stringify(value);return {ok:status>=200&&status<300,status,body:new ReadableStream({start(controller){controller.enqueue(new TextEncoder().encode(payload));controller.close();}})};}
async function main(){
  let checks=0;
  assert(!/localStorage|sessionStorage|innerHTML|document\.cookie/.test(literal('Script')));
  const html=literal('Html');for(const id of html.matchAll(/<(?:input|select)[^>]*id="([^"]+)"/g))assert(html.includes('for="'+id[1]+'"'));
  checks++;
  session();responder=async()=>response(200,{state:'AwaitingClarification'});
  const value=await run(`api('/api/v1/workspaces/${workspace}/runs')`);
  assert.equal(value.state,'AwaitingClarification');assert.equal(requests[0].options.redirect,'error');assert.equal(requests[0].options.credentials,'omit');assert.equal(requests[0].options.cache,'no-store');assert(!requests[0].url.includes(context.syntheticBearer));
  checks++;
  run('review={digest:"prior"}; approved={digest:"prior"}; question={};credit={};el("results").append("sensitive");clearScope()');
  assert.equal(run('workspace'),null);assert.equal(run('review'),null);assert.equal(run('question'),null);assert.equal(elements.get('results').children.length,0);assert.equal(elements.get('publish').disabled,true);
  checks++;
  session();let complete;responder=()=>new Promise(resolve=>complete=resolve);const pending=run(`api('/api/v1/workspaces/${workspace}/runs')`);run('logout()');complete(response(200,[{sensitive:'late'}]));await assert.rejects(pending,/response discarded/);assert.equal(elements.get('results').children.length,0);assert.equal(run('bearer'),null);
  checks++;
  session();responder=async()=>response(401,{unsafe:'never display this response'});await assert.rejects(run(`api('/api/v1/workspaces/${workspace}/runs')`),/Session expired/);assert.equal(run('bearer'),null);assert.equal(run('workspace'),null);
  checks++;
  session();responder=async()=>response(409,{unsafe:'never display this response'});run('review={};approved={};el("approval").checked=true');await assert.rejects(run(`api('/api/v1/workspaces/${workspace}/runs')`),/Stale revision/);assert.equal(run('review'),null);assert.equal(run('approved'),null);assert.equal(elements.get('approval').checked,false);
  checks++;
  session();responder=async()=>response(200,'x'.repeat(1048576));await assert.rejects(run(`api('/api/v1/workspaces/${workspace}/runs')`),/client limit/);checks++;
  run('render([{name:"<script>bad()</script>",status:null}],"Task table")');const table=elements.get('results').children[1];assert.equal(table.tag,'table');assert.equal(table.children[2].children[0].textContent,'<script>bad()</script>');assert.equal(table.children[2].children[1].textContent,'Unknown');checks++;
  assert(literal('CallbackScript').indexOf('history.replaceState')<literal('CallbackScript').indexOf('postMessage'));assert(literal('Script').includes('event.source!==popup'));assert(literal('Script').includes('event.origin!==location.origin'));assert(literal('Script').includes('event.data.state!==state'));assert(literal('Script').includes('code_challenge_method:"S256"'));checks++;
  run('render({availableUsd:2,mode:0,diff:"line1\\nline2"},"Credit and evidence")');const details=elements.get('results').children[1];assert.equal(details.tag,'table');assert.equal(details.children[1].children[0].textContent,'Available USD');assert.equal(details.children[2].children[1].textContent,'Analyze');assert.equal(details.children[3].children[1].children[0].textContent,'line1\nline2');checks++;
  session();responder=async()=>response(200,{modes:[{mode:0,distinctCompleted:2}]});await elements.get('usage').listeners.click();const meter=elements.get('results').children.find(child=>child.tag==='meter');assert.equal(meter.value,2);assert.equal(meter['aria-label'],'Analyze: 2 completed tasks');checks++;
  const selection={workspace,task:crypto.randomUUID(),run:crypto.randomUUID()};
  const changes={evidence:{run:selection.run,taskRevision:'v1',diffDigest:'D'.repeat(64),baseRevisions:{repo:'a'.repeat(40)}},reportDigest:'A'.repeat(64),changes:[]};
  const publication={digest:'F'.repeat(64),manifest:{...selection,taskRevision:'v1',diffDigest:changes.evidence.diffDigest,reportDigest:changes.reportDigest,git:{repositoryKey:'repo',baseCommit:'a'.repeat(40)}}};
  function matches(c,p){context.bindingChanges=c;context.bindingPublication=p;context.bindingSelection=selection;return run('matchesReview(bindingChanges,bindingPublication,bindingSelection)');}
  assert.equal(matches(changes,publication),true);checks++;
  for(const mutate of [c=>c.reportDigest='B'.repeat(64),c=>c.evidence.diffDigest='E'.repeat(64),c=>c.evidence.baseRevisions.repo='b'.repeat(40),c=>c.evidence.run=crypto.randomUUID(),c=>delete c.reportDigest]){
    const mismatched=structuredClone(changes);mutate(mismatched);assert.equal(matches(mismatched,publication),false);checks++;
  }
  for(const key of ['workspace','task','run']){const mismatched=structuredClone(publication);mismatched.manifest[key]=crypto.randomUUID();assert.equal(matches(changes,mismatched),false);checks++;}
  session();elements.get('task').value=selection.task;elements.get('run').value=selection.run;
  responder=async url=>response(200,url.endsWith('/candidate/review')?{...changes,reportDigest:'B'.repeat(64)}:publication);
  const before=requests.length;await elements.get('review').listeners.click();assert.equal(run('review'),null);assert.equal(elements.get('approve').disabled,true);assert.equal(elements.get('publish').disabled,true);await elements.get('approve').listeners.click();assert.equal(requests.slice(before).filter(request=>request.options.method==='POST').length,0);checks++;
  session();elements.get('obs-view').value='financial';
  const financial={version:1,workspace,view:'financial',source:'Synthetic provider rehearsal',
    fromUtc:'2026-12-01',untilUtc:'2026-12-05',asOfUtc:'2026-12-05',data:{knownSettledUsd:1.75,heldUsd:null}};
  responder=async()=>response(200,financial);await run('dashboard()');
  assert.equal(elements.get('obs-results').children[1].children[1].children[1].textContent,'1.75');
  assert.equal(elements.get('obs-results').children[1].children[2].children[1].textContent,'Unknown');checks++;
  responder=async()=>response(200,{...financial,data:{...financial.data,
    spendingEstimate:{version:1,eligiblePaidDispatches:3,estimatedDispatches:1,estimatedUsd:null,coveredEstimatedUsd:0.25},
    attribution:[{dimension:'repository-base',value:'unbound',knownUsd:1.75}]}});
  await run('dashboard()');
  const displayed = elements.get('obs-results').children;
  assert(displayed.some(element=>element.textContent==='Spending estimate (USD)'));
  const forecast=displayed.find(element=>element.tag==='table');
  assert.deepEqual(forecast.children.slice(-2).map(row=>row.children[1].textContent),['Unknown','0.25']);
  assert.equal(displayed.find(element=>element.tag==='select').children[0].textContent,'Repository and base revision');checks++;
  responder=async()=>response(200,{...financial,workspace:crypto.randomUUID()});await run('dashboard()');
  assert.equal(elements.get('obs-results').children.length,0);checks++;
  responder=()=>new Promise(resolve=>complete=resolve);const late=run('dashboard()');run('clearScope()');
  complete(response(200,financial));await late;assert.equal(elements.get('obs-results').children.length,0);checks++;
  session();elements.get('obs-view').value='incidents';const rule=crypto.randomUUID();
  responder=async()=>response(200,[{state:'Open',rule,revision:3,severity:'Warning'}]);await run('dashboard()');
  const acknowledge=elements.get('obs-results').children.find(c=>c.textContent==='Acknowledge '+rule);
  assert.ok(acknowledge);
  responder=async(url,opts)=>opts.method==='POST'?response(200,{}):response(200,[{state:'Acknowledged',rule,revision:4}]);
  await acknowledge.listeners.click();
  assert(requests.some(r=>r.options.method==='POST'&&r.url.endsWith('/incidents/'+rule+'/ack?revision=3')));
  assert(!elements.get('obs-results').children.some(c=>c.textContent==='Acknowledge '+rule));checks++;
  session();
  const unresolved={job:crypto.randomUUID(),dispatch:crypto.randomUUID(),version:7,reason:'UncertainDispatch'};
  responder=async()=>response(200,[unresolved]);
  await elements.get('recovery-load').listeners.click();
  const select=elements.get('recovery-case');assert.equal(select.children[0].value,unresolved.job);select.value=unresolved.job;
  responder=async()=>response(200,{status:'Applied',state:'Completed'});
  await elements.get('recovery-apply').listeners.click();
  assert(requests.at(-1).url.endsWith('/reconciliation/'+unresolved.job+'/receipts/'+unresolved.dispatch+'?version=7'));
  assert.equal(requests.at(-1).options.method,'POST');assert.equal(requests.at(-1).options.body,undefined);checks++;
  responder=()=>new Promise(resolve=>complete=resolve);const loading=elements.get('recovery-load').listeners.click();
  run('clearScope()');complete(response(200,[unresolved]));await loading;
  assert.equal(select.children.length,0);assert.equal(elements.get('recovery-apply').disabled,true);checks++;
  session();responder=async()=>response(200,{state:'Published'});
  for(const id of ['task','run'])document.getElementById(id).value=workspace;
  const savedSeal='A'.repeat(64);document.getElementById('recovery-digest').value=savedSeal;
  const beforeLookup=requests.length;
  await document.getElementById('draft-reconcile').listeners.click();
  assert.equal(requests.length,beforeLookup+1);
  assert.equal(requests.at(-1).options.method,'POST');
  assert(requests.at(-1).url.endsWith('/candidate/publication/'+savedSeal+'/reconcile'));checks++;
  console.log(`${checks} portal contract checks passed`);
}
main().catch(()=>{console.error('Portal contract check failed');process.exitCode=1;});
