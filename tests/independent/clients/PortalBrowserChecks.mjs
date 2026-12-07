// Synthetic HTTPS issuer/API transport; renders the exact production portal assets.
// Run with PLAYWRIGHT_MODULE=/absolute/path/to/playwright and PLAYWRIGHT_BROWSERS_PATH.
import { createRequire } from 'node:module';
import { readFileSync, mkdtempSync } from 'node:fs';
import { randomUUID, createHash } from 'node:crypto';
import assert from 'node:assert/strict';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
const screenshots = mkdtempSync(join(tmpdir(), 'orchestrix-t06-browser-'));
console.log('Screenshot directory: ' + screenshots);
const require = createRequire(import.meta.url);
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || 'playwright');
const source = readFileSync(new URL('../../../src/Orchestrix.Worker/Management/TeamPortal.cs', import.meta.url), 'utf8');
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
  const config={issuer,discovery:issuer+'/discovery',authorizationEndpoint:issuer+'/authorize',tokenEndpoint:issuer+'/token',clientId:'synthetic-public-client',redirectUri:origin+'/team/callback',resourceParameter:'resource',resource:'synthetic-api',scope:'workspace:read workflow:run question:read question:answer workflow:review workflow:approve-publication workspace:admin'};
  const scripts={'/team':['Html','text/html'],'/team/callback':['CallbackHtml','text/html'],'/team/app.js':['Script','text/javascript'],'/team/callback.js':['CallbackScript','text/javascript'],'/team/style.css':['Style','text/css']};
  let challenge, approved=false, published=0, answered=false, stale=false, revoked=false, delayTasks=false, delayed, mismatch=false;
  let credit=5, version=2;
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
      if(url.pathname.endsWith('/observability/financial')){
        assert.ok(url.searchParams.get('from')<url.searchParams.get('until'));
        return reply({version:1,workspace,view:'financial',source:'Synthetic provider rehearsal',
          fromUtc:url.searchParams.get('from'),untilUtc:url.searchParams.get('until'),asOfUtc:'2026-12-05T00:00:00Z',
          data:{currency:'USD',knownSettledUsd:2.25,heldUsd:null,unknownCharges:1}});
      }
      if(url.pathname.endsWith('/observability/tasks/'+task+'/runs/'+run)){
        assert.equal(url.searchParams.get('after'),'0');
        return reply({version:1,workspace,task,run,source:'Synthetic provider rehearsal',revision:'v1',state:'Completed',
          stages:[{role:'author',state:'Completed',provider:'qualified-author',funding:'Local',plannedFunding:'Local'},
            {role:'author-revision',state:'NotRun',provider:'qualified-author',funding:'Unknown',plannedFunding:'MeteredMonetary'}],
          events:[{sequence:5,kind:'JobTransition',state:5}],spans:[],candidate:null,nextAfter:null});
      }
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
      if(url.pathname.endsWith('/runs/'+run+'/graph'))return reply({version:1,run,stages:[
        {role:'review',prerequisites:['author'],state:'Pending',provider:'qualified-reviewer',model:'fixture-v1',resources:[]}]});
      if(url.pathname.endsWith('/runs/'+run))return reply({id:run,state:'AwaitingClarification'},request.method()==='POST'?202:200);
    }
    return reply({},404);
  });
  async function login(){await page.getByRole('button',{name:'Sign in',exact:true}).click();try{await page.getByRole('status').filter({hasText:'Signed in. Select your workspace.'}).waitFor();}catch(error){console.log('UI STATUS',await page.locator('#status').textContent());throw error;}await page.getByLabel('Workspace ID',{exact:true}).fill(workspace);await page.getByRole('button',{name:'Select workspace',exact:true}).click();await page.getByRole('heading',{name:'Current membership',exact:true}).waitFor();}
  await page.goto(origin+'/team');
  check(await page.title()==='Orchestrix workspace' && await page.getByRole('heading',{name:'My work',exact:true}).isVisible(),'page identity and meaningful content');
  await login();check(!!challenge,'public PKCE popup sign-in validates code challenge');
  await page.getByRole('button',{name:'Assigned work',exact:true}).click();await page.getByText('Synthetic assigned work',{exact:true}).waitFor();
  check(await page.getByRole('table').count()===1,'assigned work renders an accessible table');
  await page.getByLabel('Task ID',{exact:true}).fill(task);await page.getByLabel('Run ID',{exact:true}).fill(run);
  await page.getByRole('button',{name:'Start run',exact:true}).click();await page.getByRole('status').filter({hasText:'Waiting.'}).waitFor();
  check((await page.locator('#status').textContent()).includes('no automatic answers'),'waiting state has no automatic answer');
  await page.getByRole('button',{name:'Stage graph',exact:true}).click();
  const stages=page.getByRole('table',{name:'Execution stages',exact:true});
  await stages.waitFor();
  check((await stages.textContent()).includes('qualified-reviewer') && (await stages.textContent()).includes('author'),
    'stage graph presents recipient and prerequisite');
  await page.getByRole('button',{name:'Outstanding questions',exact:true}).click();
  const answerButton=page.getByRole('button',{name:'Answer questions for run '+run,exact:true});await answerButton.focus();await page.keyboard.press('Enter');
  await page.getByLabel('Apply the reviewed change?',{exact:true}).fill('yes');await page.getByRole('button',{name:'Submit answers for this revision',exact:true}).focus();await page.keyboard.press('Enter');
  await page.getByRole('heading',{name:'Scoped answer result',exact:true}).waitFor();check(answered,'keyboard-only question action posts exact scoped answer');
  mismatch=true;await page.getByRole('button',{name:'Review candidate and publication manifest',exact:true}).click();await page.getByRole('status').filter({hasText:'Review evidence changed'}).waitFor();check(await page.getByRole('button',{name:'Approve exact manifest',exact:true}).isDisabled()&&!approved,'changed report between review and manifest blocks approval');mismatch=false;
  await page.getByRole('button',{name:'Review candidate and publication manifest',exact:true}).focus();await page.keyboard.press('Enter');await page.getByRole('heading',{name:'Exact publication manifest',exact:true}).waitFor();
  check((await page.getByLabel('Reviewed manifest digest',{exact:true}).inputValue())===digest && await page.getByText('example.txt',{exact:false}).count()>0,'keyboard review renders diff and exact digest');
  await page.getByRole('button',{name:'Approve exact manifest',exact:true}).click();check(!approved,'approval requires explicit review checkbox');
  await page.getByLabel('I reviewed this exact manifest and approve draft publication.',{exact:true}).focus();await page.keyboard.press('Space');await page.getByRole('button',{name:'Approve exact manifest',exact:true}).focus();await page.keyboard.press('Enter');
  await page.getByRole('status').filter({hasText:'Exact manifest approved.'}).waitFor();check(approved&&published===0,'approval and publication remain separate');
  page.once('dialog',dialog=>dialog.accept());await page.getByRole('button',{name:'Publish approved draft',exact:true}).click();await page.getByRole('heading',{name:'Publication result',exact:true}).waitFor();check(published===1,'confirmed publication sends one request');
  await page.getByText('Workspace administration',{exact:true}).click();await page.getByRole('button',{name:'Members',exact:true}).click();await page.getByRole('status').filter({hasText:'Permission denied.'}).waitFor();check(true,'server permission denial shown');
  await page.getByLabel('Member ID',{exact:true}).fill(member);await page.getByRole('button',{name:'Load credit and version',exact:true}).click();await page.getByRole('heading',{name:'Credit before change and version',exact:true}).waitFor();await page.getByLabel('Credit change',{exact:true}).selectOption('1');await page.getByLabel('USD (up to six decimal places)',{exact:true}).fill('2');await page.getByLabel('Reason',{exact:true}).fill('Synthetic top-up');await page.getByRole('button',{name:'Apply versioned credit change',exact:true}).click();await page.getByRole('heading',{name:'Credit before and after (server result)',exact:true}).waitFor();check(credit===7&&version===3,'quota update displays authoritative before/after');
  await page.getByRole('button',{name:'My usage',exact:true}).click();await page.getByRole('heading',{name:'Mode totals (same API values)',exact:true}).waitFor();check((await page.getByRole('table',{name:'Mode totals (same API values)',exact:true}).textContent()).includes('3'),'usage table retains API totals');
  await page.getByLabel('Dashboard',{exact:true}).selectOption('financial');
  await page.getByRole('button',{name:'Load dashboard',exact:true}).click();
  await page.getByRole('table',{name:'Financial',exact:true}).waitFor();
  check((await page.locator('#obs-results').textContent()).includes('2.25') &&
    (await page.locator('#obs-results').textContent()).includes('Unknown') &&
    (await page.locator('#obs-status').textContent()).includes('Synthetic provider rehearsal'),
    'dashboard reports known charge, unknown exposure and source');
  await page.getByRole('button',{name:'Investigate run',exact:true}).click();
  await page.getByRole('table',{name:'Stage execution and funding',exact:true}).waitFor();
  check((await page.getByRole('table',{name:'Stage execution and funding',exact:true}).textContent()).includes('NotRun') &&
    (await page.getByRole('table',{name:'Committed run events',exact:true}).textContent()).includes('JobTransition'),
    'investigation shows materialization and committed event evidence');
  await page.screenshot({path:join(screenshots, 'desktop.png'),fullPage:true});
  stale=true;await page.getByRole('button',{name:'Review candidate and publication manifest',exact:true}).click();await page.getByRole('heading',{name:'Exact publication manifest',exact:true}).waitFor();await page.getByLabel('I reviewed this exact manifest and approve draft publication.',{exact:true}).check();await page.getByRole('button',{name:'Approve exact manifest',exact:true}).click();await page.getByRole('status').filter({hasText:'Stale revision'}).waitFor();check(await page.getByRole('button',{name:'Publish approved draft',exact:true}).isDisabled(),'stale approval clears publication state');
  delayTasks=true;await page.getByRole('button',{name:'Assigned work',exact:true}).click();while(!delayed)await new Promise(resolve=>setTimeout(resolve,10));await page.getByLabel('Workspace ID',{exact:true}).fill(other);await page.getByRole('button',{name:'Select workspace',exact:true}).click();await page.getByRole('heading',{name:'Current membership',exact:true}).waitFor();delayed();await page.getByRole('status').filter({hasText:'response discarded'}).waitFor();check(await page.getByText('Synthetic assigned work',{exact:true}).count()===0,'late previous-workspace response discarded');
  revoked=true;await page.getByRole('button',{name:'Remaining credit',exact:true}).click();await page.getByRole('status').filter({hasText:'Session expired'}).waitFor();check((await page.getByLabel('Workspace ID',{exact:true}).inputValue())==='' && (await page.locator('#results').textContent())==='','revoked response clears session and cached workspace');
  await page.setViewportSize({width:390,height:844});await page.screenshot({path:join(screenshots, 'mobile.png'),fullPage:true});
  check(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),'mobile viewport has no horizontal page overflow');
  check(await page.evaluate(()=>localStorage.length===0&&sessionStorage.length===0),'no persistent browser token or workspace cache');
  check(errors.length===0,'no browser runtime errors');
  check(consoleErrors.length===3&&consoleErrors.every(value=>/status of (401|403|409)/.test(value)),'console contains only three intentionally rejected API requests');
  console.log(`Portal browser checks: ${checks} passed, 0 failed, 0 skipped.`);
} finally { await browser.close(); }
