// Synthetic HTTPS issuer/API transport; renders the exact production portal assets.
// Run with PLAYWRIGHT_MODULE=/absolute/path/to/playwright and PLAYWRIGHT_BROWSERS_PATH.
import { createRequire } from 'node:module';
import { readFileSync } from 'node:fs';
import { randomUUID, createHash } from 'node:crypto';
import assert from 'node:assert/strict';
const require = createRequire(import.meta.url);
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || 'playwright');
const source = readFileSync(new URL('../../../../src/Orchestrix.Worker/Management/TeamPortal.cs', import.meta.url), 'utf8');
function asset(name) {
  const found = source.match(new RegExp('public const string ' + name + ' = """\\n([\\s\\S]*?)\\n        """;'));
  assert.ok(found, name);
  return found[1].split('\n').map(line => line.startsWith('        ') ? line.slice(8) : line).join('\n');
}
const browser = await chromium.launch({headless:true});
let checks=0;
const check=(condition, label)=>{assert.ok(condition,label);checks++;console.log('PASS '+label);};
try {
  const context = await browser.newContext({viewport:{width:1280,height:900}});
  const page = await context.newPage();
  const errors=[], consoleErrors=[];page.on('pageerror',error=>errors.push(error.message));page.on('console',message=>{if(message.type()==='error')consoleErrors.push(message.text());});
  const origin='https://workspace.example.invalid', issuer='https://issuer.example.invalid';
  const workspace=randomUUID(), other=randomUUID(), task=randomUUID(), run=randomUUID(), member=randomUUID();
  const digest=createHash('sha256').update('synthetic reviewed manifest').digest('hex').toUpperCase();
  const bearer=randomUUID(), code=randomUUID();
  const reportDigest=createHash('sha256').update('synthetic reviewed report').digest('hex').toUpperCase();
  const diffDigest=createHash('sha256').update('synthetic reviewed diff').digest('hex').toUpperCase();
  const config={issuer,discovery:issuer+'/discovery',authorizationEndpoint:issuer+'/authorize',tokenEndpoint:issuer+'/token',clientId:'synthetic-public-client',redirectUri:origin+'/team/callback',resourceParameter:'resource',resource:'synthetic-api',scope:'workspace:read workflow:run question:read question:answer workflow:review workflow:approve-publication workspace:admin report:read report:write'};
  const scripts={'/team':['Html','text/html'],'/team/callback':['CallbackHtml','text/html'],'/team/app.js':['Script','text/javascript'],'/team/callback.js':['CallbackScript','text/javascript'],'/team/style.css':['Style','text/css']};
  let challenge, approved=false, published=0, answered=false, stale=false, revoked=false, delayTasks=false, delayed, mismatch=false;
  let credit=5, version=2, reportMode='complete', reportRequests=0, outcomePosts=0, outcomeBody;
  const prior=randomUUID();
  function report(week){return {version:1,workspace,fromUtc:week+'T00:00:00Z',toUtc:new Date(new Date(week+'T00:00:00Z').getTime()+7*86400000).toISOString(),asOfUtc:'2026-12-04T00:00:00Z',watermarkUtc:'2026-12-03T00:00:00Z',provisional:false,coverage:'complete',policy:{minimumPeople:5},adoption:{eligibleHumans:10,activeHumans:6,repeatEligibleHumans:4,repeatActiveHumans:3},outcomes:{admitted:12,accepted:8,rejected:2,cancelled:1,open:1},metering:{knownAttempts:14,expectedAttempts:14,knownTokens:96000,tokensPerAcceptedTask:reportMode==='partial'?null:12000,state:reportMode==='partial'?'incomplete':'complete'},suggestions:[],tasks:[{task}]};}

  const cors={'access-control-allow-origin':origin,'cache-control':'no-store'};
  await context.route('**/*',async route=>{
    const request=route.request(), url=new URL(request.url());
    const reply=(value,status=200,headers={})=>route.fulfill({status,headers:{...cors,...headers},contentType:'application/json',body:JSON.stringify(value)});
    if(url.origin===issuer){
      if(url.pathname==='/discovery')return reply({issuer,authorization_endpoint:config.authorizationEndpoint,token_endpoint:config.tokenEndpoint,code_challenge_methods_supported:['S256']});
      if(url.pathname==='/authorize'){
        challenge=url.searchParams.get('code_challenge');
        assert.equal(url.searchParams.get('code_challenge_method'),'S256');
        return route.fulfill({contentType:'text/html',body:'<script>location.replace('+JSON.stringify(config.redirectUri+'?code='+code+'&state='+url.searchParams.get('state'))+')</script>'});
      }
      if(url.pathname==='/token'){
        const form=new URLSearchParams(request.postData());
        assert.equal(form.get('code'),code);
        assert.equal(createHash('sha256').update(form.get('code_verifier')).digest('base64url'),challenge);
        return reply({token_type:'Bearer',access_token:bearer});
      }
    }
    if(url.origin!==origin)throw new Error('Unexpected external request');
    if(scripts[url.pathname]){const [name,type]=scripts[url.pathname];return route.fulfill({contentType:type,body:asset(name),headers:{'cache-control':'no-store','referrer-policy':'no-referrer','x-content-type-options':'nosniff',...(type==='text/html'?{'content-security-policy':"default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self' "+issuer+"; frame-ancestors 'none'; base-uri 'none'; form-action 'none'"}:{})}});}
    if(url.pathname==='/team/registration')return reply(config);
    if(url.pathname.startsWith('/api/')){
      assert.equal(request.headers().authorization,'Bearer '+bearer);
      assert.ok(!url.href.includes(bearer));
      if(revoked)return reply({},401);
      if(url.pathname.endsWith('/outcomes')){outcomePosts++;outcomeBody=JSON.parse(request.postData());return reply({status:'Applied',revision:3});}
      if(url.pathname.includes('/reports/tasks/'))return reply({revision:2,outcomes:[{operation:prior,run,disposition:'Rejected'}],runs:[{run,taskRevision:'v1',mode:1,candidateDigest:diffDigest,reportDigest}]});
      if(url.pathname.includes('/reports/')){reportRequests++;if(reportMode==='denied')return reply({},403);const week=url.searchParams.get('week'),scope=url.pathname.endsWith('/aggregate')?'aggregate':'self';const projected=report(week);if(scope==='aggregate'){projected.tasks=[];projected.adoption.repeatEligibleHumans=6;projected.adoption.repeatActiveHumans=5;}return reply({state:reportMode==='suppressed'?'suppressed':scope==='aggregate'?'frozen':'current',scope,subject:scope==='aggregate'?null:member,releaseId:null,report:reportMode==='suppressed'?null:projected});}
      if(url.pathname.endsWith('/membership'))return reply({principal:member,status:'Active'});
      if(url.pathname.endsWith('/backlog')){
        if(delayTasks){delayTasks=false;await new Promise(resolve=>delayed=resolve);}
        return reply([{id:task,owner:member,revision:'v1',status:'open',title:'Synthetic assigned work'}]);
      }
      if(url.pathname.endsWith('/questions'))return reply(answered?[]:[{run,task,scope:{workspace,task,revision:'v1'},id:randomUUID(),version:1,gaps:[{key:'acceptance',question:'Apply the reviewed change?',issue:0}]}]);
      if(url.pathname.endsWith('/clarification/answer')){const body=JSON.parse(request.postData());assert.equal(body.scope.workspace,workspace);assert.equal(body.values.acceptance,'yes');answered=true;return reply({},204);}
      if(url.pathname.endsWith('/candidate/review'))return reply({evidence:{run,taskRevision:'v1',diffDigest,baseRevisions:{repo:'base-fixture'}},reportDigest:mismatch?'0'.repeat(64):reportDigest,changes:[{path:'example.txt',before:{encoding:'utf-8',content:'old'},after:{encoding:'utf-8',content:'new'}}]});
      if(url.pathname.endsWith('/candidate/publication'))return reply({manifest:{workspace,task,run,taskRevision:'v1',diffDigest,reportDigest,git:{repositoryKey:'repo',baseCommit:'base-fixture',candidateCommit:'candidate-fixture'},requiredChecks:['unit']},digest});
      if(url.pathname.endsWith('/approve')){assert.ok(url.pathname.includes(digest));if(stale)return reply({},409);approved=true;return reply({status:'Applied'},202);}
      if(url.pathname.endsWith('/publish')){assert.ok(approved);published++;return reply({state:'Published',pullRequest:{url:'https://source.example.invalid/draft/1'}});}
      if(url.pathname.endsWith('/credit-adjustments')){const body=JSON.parse(request.postData());if(body.version!==version)return reply({},409);const before=credit;credit+=body.usd;version++;return reply({version,before:{availableUsd:before},after:{availableUsd:credit}});}
      if(url.pathname.endsWith('/balance'))return reply({version,balance:{availableUsd:credit,reservedUsd:0,settledUsd:0}});
      if(url.pathname.includes('/activity'))return reply({currency:'USD',providerSettledUsd:2,modes:[{mode:0,distinctRequested:3,distinctCompleted:2}]});
      if(url.pathname.endsWith('/members'))return reply([],403);
      if(url.pathname.endsWith('/runs/'+run))return reply({id:run,state:'AwaitingClarification'},request.method()==='POST'?202:200);
    }
    return reply({},404);
  });
  async function login(){await page.getByRole('button',{name:'Sign in',exact:true}).click();try{await page.getByRole('status').filter({hasText:'Signed in. Select your workspace.'}).waitFor();}catch(error){console.log('UI STATUS',await page.locator('#status').textContent());throw error;}await page.getByLabel('Workspace ID',{exact:true}).fill(workspace);await page.getByRole('button',{name:'Select workspace',exact:true}).click();await page.getByRole('heading',{name:'Current membership',exact:true}).waitFor();}

  await page.goto(origin+'/team');await login();check(!!challenge,'synthetic PKCE sign-in');
  await page.getByLabel('Week starting Monday (UTC)',{exact:true}).fill('2026-11-23');
  async function load(){await page.getByRole('button',{name:'View weekly report',exact:true}).click();await page.locator('#report-status').filter({hasText:'Reports shown exactly'}).waitFor();}
  await load();check(reportRequests===4,'four disjoint weekly requests');
  check(JSON.stringify(await page.locator('#report-results meter').evaluateAll(nodes=>nodes.map(n=>n.value)))===JSON.stringify([8,8,8,8,12000,12000,12000,12000]),'personal chart uses exact API totals');
  check((await page.locator('#report-results').textContent()).includes('96000') && await page.locator('#report-results table').count()>4,'chart measures have accessible detailed tables');
  await page.getByLabel('Report scope',{exact:true}).selectOption('aggregate');await load();
  check(JSON.stringify(await page.locator('#report-results meter').evaluateAll(nodes=>nodes.map(n=>n.value)))===JSON.stringify([6,6,6,6,5,5,5,5]),'adoption and repeat chart totals match server');
  reportMode='suppressed';await load();check(await page.locator('#report-results meter').count()===0 && (await page.locator('#report-results').textContent()).includes('Suppressed'),'suppression does not become zero');
  reportMode='partial';await page.getByLabel('Report scope',{exact:true}).selectOption('self');await load();check(await page.locator('#report-results meter').count()===4 && (await page.locator('#report-results').textContent()).includes('no comparable ratio'),'partial metering suppresses efficiency ratio');
  await page.getByText('Confirm or correct a reviewed task outcome',{exact:true}).click();
  await page.getByLabel('Outcome task ID',{exact:true}).fill(task);await page.getByRole('button',{name:'Inspect current task outcome',exact:true}).click();await page.getByRole('heading',{name:'Current outcome history and review bindings',exact:true}).waitFor();
  await page.getByLabel('Explicit outcome',{exact:true}).selectOption('Accepted');await page.getByLabel('Prior operation ID being corrected (empty for first confirmation)',{exact:true}).fill(prior);
  await page.getByRole('button',{name:'Record reviewed outcome',exact:true}).click();check(outcomePosts===0,'outcome requires explicit checkbox');
  await page.getByRole('button',{name:'Inspect current task outcome',exact:true}).click();await page.locator('#outcome-status').filter({hasText:'Review the evidence'}).waitFor();await page.getByLabel('Explicit outcome',{exact:true}).selectOption('Accepted');await page.getByLabel('Prior operation ID being corrected (empty for first confirmation)',{exact:true}).fill(prior);
  await page.getByLabel('Reviewed material rework (preserve when correcting unless correcting this fact)',{exact:true}).check();
  await page.getByLabel('I explicitly confirm this reviewed outcome; this does not approve publication.',{exact:true}).focus();await page.keyboard.press('Space');await page.getByRole('button',{name:'Record reviewed outcome',exact:true}).focus();await page.keyboard.press('Enter');await page.locator('#outcome-status').filter({hasText:'Reviewed outcome recorded'}).waitFor();
  check(outcomePosts===1&&outcomeBody.expectedRevision===2&&outcomeBody.supersedes===prior&&outcomeBody.candidateDigest===diffDigest&&outcomeBody.reportDigest===reportDigest&&outcomeBody.disposition==='Accepted'&&outcomeBody.materialRework===true&&!Object.hasOwn(outcomeBody,'submission')&&published===0,'keyboard correction binds reviewed revision without publication');
  reportMode='denied';await page.getByRole('button',{name:'View weekly report',exact:true}).click();await page.locator('#report-status').filter({hasText:'Reporting unavailable'}).waitFor();check((await page.locator('#report-results').textContent())==='','revoked report details cleared');
  await page.getByRole('button',{name:'Remaining credit',exact:true}).click();await page.getByRole('heading',{name:'Remaining credit',exact:true}).waitFor();check(true,'report denial leaves normal API access usable');
  await page.setViewportSize({width:390,height:844});check(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),'mobile layout has no page overflow');
  check(await page.evaluate(()=>localStorage.length===0&&sessionStorage.length===0),'no persistent browser credentials or reports');check(errors.length===0,'no browser runtime errors');
  console.log('Reporting browser checks: '+checks+' passed, 0 failed, 0 skipped.');
} finally { await browser.close(); }
