'use strict';
// T08 shipped reporting client contract tests against a synthetic DOM/API.
// No network, issuer, inference or persistent browser credentials.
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
const task=crypto.randomUUID(), workRun=crypto.randomUUID(), subject=crypto.randomUUID();
function report(week){return {version:1,workspace,fromUtc:week+'T00:00:00Z',toUtc:new Date(new Date(week+'T00:00:00Z').getTime()+7*86400000).toISOString(),asOfUtc:'2026-12-04T00:00:00Z',watermarkUtc:'2026-12-03T00:00:00Z',provisional:false,coverage:'complete',policy:{minimumPeople:5},adoption:{eligibleHumans:10,activeHumans:6,repeatEligibleHumans:4,repeatActiveHumans:3},outcomes:{admitted:12,accepted:8,rejected:2,cancelled:1,open:1},metering:{knownAttempts:14,expectedAttempts:14,knownTokens:96000,tokensPerAcceptedTask:12000,state:'complete'},suggestions:[],tasks:[{task}]};}
function envelope(url, scope='self'){const week=new URL(url,'https://management.invalid').searchParams.get('week');return {state:scope==='aggregate'?'frozen':'current',scope,subject:scope==='aggregate'?null:subject,releaseId:null,report:report(week)};}
function reportSelection(scope='self'){session();elements.get('report-week').value='2026-11-23';elements.get('report-scope').value=scope;elements.get('report-member').value=subject;}
function keepApproval(){run('review={path:"review",digest:"digest"};approved={path:"review",digest:"digest"};el("approval").checked=true;el("approve").disabled=false;el("publish").disabled=false;');}
async function main(){let checks=0;
  reportSelection();keepApproval();responder=async()=>response(503,{});await assert.rejects(run("api('/reports','GET',undefined,false)"));assert.equal(run('review.digest'),'digest');assert.equal(elements.get('approval').checked,true);assert.equal(elements.get('publish').disabled,false);checks++;
  reportSelection();responder=async url=>response(200,envelope(url));let before=requests.length;await run('loadReports()');assert.equal(requests.length-before,4);assert(requests.slice(before).every(request=>request.url.includes('/reports/self?week=')&&!request.url.includes('asOf')));const meters=elements.get('report-results').children.filter(child=>child.tag==='meter');assert.deepEqual(meters.map(m=>m.value),[8,8,8,8,12000,12000,12000,12000]);checks++;
  reportSelection('aggregate');responder=async url=>{const e=envelope(url,'aggregate');e.report.tasks=[];e.report.adoption.repeatEligibleHumans=6;e.report.adoption.repeatActiveHumans=5;if(url.endsWith('2026-11-02')){e.state='suppressed';e.report=null;}return response(200,e);};await run('loadReports()');assert.deepEqual(elements.get('report-results').children.filter(child=>child.tag==='meter').map(m=>m.value),[6,6,6,5,5,5]);assert(elements.get('report-results').children.some(child=>child.textContent.includes('Suppressed — no counts')));checks++;
  reportSelection();responder=async url=>{const e=envelope(url);e.report.metering.tokensPerAcceptedTask=null;e.report.metering.state='incomplete';return response(200,e);};await run('loadReports()');assert.equal(elements.get('report-results').children.filter(child=>child.tag==='meter').length,4);assert(elements.get('report-results').children.some(child=>child.textContent.includes('no comparable ratio')));checks++;
  reportSelection();let complete;responder=()=>new Promise(resolve=>complete=resolve);const pending=run('loadReports()');run('clearReports()');complete(response(200,envelope('/reports?week=2026-11-02')));await pending;assert.equal(elements.get('report-results').children.length,0);checks++;
  reportSelection();keepApproval();responder=async()=>response(403,{});await run('loadReports()');assert.equal(elements.get('report-results').children.length,0);assert.equal(run('review.digest'),'digest');assert.equal(elements.get('publish').disabled,false);checks++;
  reportSelection();responder=async url=>{const e=envelope(url);e.report.workspace=crypto.randomUUID();return response(200,e);};await run('loadReports()');assert.equal(elements.get('report-results').children.length,0);checks++;
  reportSelection();responder=async url=>{const e=envelope(url);e.report.suggestions=Array(6).fill({});return response(200,e);};await run('loadReports()');assert.equal(elements.get('report-results').children.length,0);checks++;
  reportSelection();elements.get('report-task').value=task;responder=async()=>response(200,{revision:2,outcomes:[],runs:[{run:workRun,taskRevision:'v1',mode:'Build',candidateDigest:'A'.repeat(64),reportDigest:'B'.repeat(64)}]});await run('loadOutcome()');elements.get('outcome-run').value=workRun;elements.get('outcome-disposition').value='Accepted';before=requests.length;await elements.get('outcome-save').listeners.click();assert.equal(requests.length,before);checks++;
  await run('loadOutcome()');elements.get('outcome-run').value=workRun;elements.get('outcome-disposition').value='Accepted';elements.get('outcome-confirmed').checked=true;elements.get('outcome-rework').checked=true;const prior=crypto.randomUUID();elements.get('outcome-supersedes').value=prior;responder=async()=>response(200,{status:'Applied',revision:3});await elements.get('outcome-save').listeners.click();const sent=requests.at(-1);assert(sent.url.endsWith('/reports/tasks/'+task+'/outcomes'));const body=JSON.parse(sent.options.body);assert.equal(body.expectedRevision,2);assert.equal(body.supersedes,prior);assert.equal(body.run,workRun);assert.equal(body.candidateDigest,'A'.repeat(64));assert.equal(body.reportDigest,'B'.repeat(64));assert.equal(body.disposition,'Accepted');assert.equal(body.materialRework,true);assert(!Object.hasOwn(body,'submission'));assert.equal(run('review.digest'),'digest');checks++;
  reportSelection();responder=async()=>response(401,{});await run('loadReports()');assert.equal(run('bearer'),null);assert.equal(run('workspace'),null);assert.equal(elements.get('report-results').children.length,0);assert.equal(elements.get('outcome-results').children.length,0);checks++;
  console.log(`Reporting portal checks: ${checks} passed, 0 failed.`);
}
main().catch(error=>{console.error(error instanceof assert.AssertionError?'Reporting assertion failed: '+error.message:'Reporting portal check failed');process.exitCode=1;});
