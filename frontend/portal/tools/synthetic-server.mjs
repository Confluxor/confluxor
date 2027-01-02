import { createHash } from 'node:crypto';
import { readFileSync, mkdtempSync, rmSync } from 'node:fs';
import { createServer } from 'node:https';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { execFileSync } from 'node:child_process';

const port = Number(process.env.FRONTEND_FIXTURE_PORT ?? '4187');
const origin = 'https://127.0.0.1:' + port;
const login = process.env.FRONTEND_FIXTURE_LOGIN ?? 'engineer';
if (!['engineer', 'admin'].includes(login)) throw new Error('Unknown synthetic preview identity.');
const root = mkdtempSync(join(tmpdir(), 'confluxor-portal-test-'));
const key = join(root, 'tls.key');
const cert = join(root, 'tls.pem');
execFileSync('openssl', ['req','-x509','-newkey','rsa:2048','-nodes','-days','1','-subj','/CN=127.0.0.1',
  '-addext','subjectAltName=IP:127.0.0.1','-keyout',key,'-out',cert], { stdio: 'ignore' });

export const W = '00000000-0000-0000-0000-000000000001';
export const B = '00000000-0000-0000-0000-000000000002';
export const T = '00000000-0000-0000-0000-000000000010';
export const R = '00000000-0000-0000-0000-000000000020';
export const USER = '00000000-0000-0000-0000-000000000030';
export const ADMIN = '00000000-0000-0000-0000-000000000040';
export const CONNECTION = '00000000-0000-0000-0000-000000000050';
export const RULE = '00000000-0000-0000-0000-000000000060';
export const DISPATCH = '00000000-0000-0000-0000-000000000070';
export const DIGEST = 'a'.repeat(64);
const DIFF = 'b'.repeat(64);
const REPORT = 'c'.repeat(64);
const REV = 'fixture-source-17';
const SOURCE = 'Synthetic fixture';
const stamp = '2026-12-08T08:00:00Z';
const policy = {
  rule: RULE, version: 1, metric:'QueueAgeSeconds', enabled:true, windowSeconds:3600, minimumSamples:3,
  threshold:15, atOrAbove:true, severity:2, escalateSeconds:900, baseline:null,
};
const CSP = "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'; object-src 'none'";
const provider = { provider:'fixture-local', qualification:'Qualified', verifiedAt:stamp, statusExpiresAt:'2026-12-09T08:00:00Z' };
const latest = { observedAt:stamp, processCpuCores:.27, residentBytes:23068672, hostNetworkReceiveBytesPerSecond:127, hostNetworkSendBytesPerSecond:null,
  volumeUsedBytes:4194304, databaseReadMilliseconds:4.25, exportFailures:0, databaseHealth:'Available', schemaReadiness:'Current',
  scheduler:{ queued:4, running:3, paused:2, activeLeases:3, expiredLeases:0, reconciliation:1, retryClaims:1, databaseBytes:8192, databaseConnections:2 },
  providers:[provider], authenticationDenials:2, authorizationDenials:3 };
const stages = [
  { role:'author', prerequisites:[], state:'Completed', provider:'fixture-local', actualProvider:'fixture-local', model:'fixture-v2',
    plannedFunding:'Entitlement', funding:'Entitlement', job:R, claims:1, dispatch:DISPATCH, settlement:'Known' },
  { role:'review', prerequisites:['author'], state:'NotRun', provider:'fixture-reviewer', actualProvider:null, model:'fixture-review-v1', plannedFunding:'Local', funding:null },
];

function reset() {
  return { login, runtimeHistory:false, billingReconcile:false, credentialReferences:false, discoverModels:false, manageNames:false, workspaceName:null, labelRevision:0, managedLifecycle:false, financeManaged:false, financialVersion:0, usdCeiling:"100", engineeringGenerations:false, engineeringEvents:[], policyEvents:[], installationGrant:false, revoked:false, expires:900, mode:'normal', codes:new Map(), telemetryRequests:0,
    calls:[], faviconRequests:0, approval:false, published:0, credit:5, creditVersion:2, questions:true,
    members: { [USER]:{ role:0, status:1, revision:1 }, [ADMIN]:{ role:1, status:1, revision:1 } },
    mappingVersion:1, mapping:USER, incident:'Open', incidentRevision:1, policy, recordedReceipt:false,
    reviewed:[], runs:[], runTransitions:{}, checks:new Map(), assignment:null, funding:[], sourceSync:0 };
}
let state = reset();

const read = async request => {
  let body = '';
  for await (const chunk of request) {
    body += chunk;
    if (Buffer.byteLength(body) > 16_384) throw new Error('fixture input size limit');
  }
  return body;
};
const json = (response, data, status = 200) => {
  response.writeHead(status, { 'Content-Type':'application/json' });
  response.end(status === 204 ? undefined : JSON.stringify(data));
};
function fail(response, status) { return json(response, { status }, status); }
function self(request) {
  if (request.headers.authorization === 'Bearer fixture-engineer-token') return USER;
  if (request.headers.authorization === 'Bearer fixture-admin-token') return ADMIN;
  return null;
}
function exposeTask(workspace, number = 0) {
  const title = workspace === B ? 'Secondary workspace task' : number ? 'Synthetic backlog item ' + number : 'Restore scheduled build';
  const task = number ? '00000000-0000-0000-0000-' + (100 + number).toString(16).padStart(12, '0') : T;
  return { id: task, revision:REV, ownership:'Verified', owner:state.assignment?.owner ?? USER, delegate:state.assignment?.delegate ?? null,
    source:{ workspace, connection:CONNECTION, container:'fixture/repository' }, issue: { key:'ENG-' + (38 + number), title, status:'Ready',
      description:'<img src=x onerror="window.untrusted=true">', updatedAt:stamp, url:'https://fixtures.invalid/issue/38' } };
}
function runs(workspace, principal) {
  return [{ id:R, task:T, revision:REV, requester:principal, mode:'Build', state:state.runTransitions[R] ?? (state.questions ? 'AwaitingClarification' : 'Completed'), enqueuedAt:stamp },
    ...state.runs.filter(item => item.workspace === workspace && item.requester === principal)];
}
function finance() {
  return { currency:'USD', reservedUsd:3.5, heldUsd:1.5, knownSettledUsd:2.25, unknownCharges:1, unknownExposureUsd:1.5, reconciliationBacklog:1,
    limits:[{ fundingResource:'MonetarySpend', currency:'USD', ceiling:10, consumed:2.25, held:1.5, available:6.25 }],
    attribution:[{ dimension:'provider', value:'fixture-local', effects:2, knownUsd:2.25, unknown:1, reservedUsd:3.5, heldUsd:1.5 }],
    trends:[{ admissionDayUtc:'2026-12-06', knownSettledUsd:2.25, inputTokens:56, outputTokens:120, unknownCharges:1 },
      { admissionDayUtc:'2026-12-07', knownSettledUsd:0, inputTokens:null, outputTokens:null, unknownCharges:0 }],
    consumption:[{ funding:'Local', localSlots:1, inputTokens:56, outputTokens:120 }, { funding:'Metered', inputTokens:null, outputTokens:null }],
    efficiency:[], spendingEstimate:{ estimatedUsd:null, pairedActualUsd:2.25, actualMinusEstimatedUsd:.25 } };
}
const issuer = origin + '/issuer';
const registration = { issuer, discovery:issuer + '/metadata', authorizationEndpoint:issuer + '/authorize', tokenEndpoint:issuer + '/token',
  redirectUri:origin + '/console/callback', resourceParameter:'resource', resource:'urn:orchestrix:synthetic', clientId:'fixture-portal', scope:'identity:read workspace:read workflow:run' };

async function serve(request, response) {
  response.setHeader('Content-Security-Policy', CSP);
  response.setHeader('Referrer-Policy', 'no-referrer');
  response.setHeader('X-Content-Type-Options', 'nosniff');
  response.setHeader('Cache-Control', 'no-store');
  const url = new URL(request.url, origin);
  const { pathname, searchParams } = url;
  const method = request.method;
  if (pathname === '/favicon.ico') state.faviconRequests++;
  if (pathname === '/__fixture/control' && method === 'POST') {
    const changes = JSON.parse(await read(request));
    if (changes.reset) state = reset();
    if (changes.individual) {
      delete state.members[USER];
      state.assignment = { owner:ADMIN, delegate:null };
    }
    if (changes.demoteAdmin) state.members[ADMIN] = { role:0, status:1, revision:state.members[ADMIN].revision + 1 };
    for (const key of ['login','revoked','expires','mode','installationGrant','managedLifecycle','engineeringGenerations','financeManaged','manageNames','discoverModels','credentialReferences','billingReconcile','runtimeHistory','delegateProviders']) if (Object.hasOwn(changes,key)) state[key] = changes[key];
    return json(response, { ok:true });
  }
  if (pathname === '/__fixture/state') {
    const { codes: discarded, ...snapshot } = state;
    void discarded;
    return json(response, snapshot);
  }
  if (pathname === '/console/registration') return json(response, registration);
  if (pathname === '/issuer/metadata') return json(response, { issuer,
    authorization_endpoint:registration.authorizationEndpoint, token_endpoint:registration.tokenEndpoint, code_challenge_methods_supported:['S256'] });
  if (pathname === '/issuer/authorize') {
    const oauthState = searchParams.get('state');
    const challenge = searchParams.get('code_challenge');
    if (!oauthState || !challenge || searchParams.get('code_challenge_method') !== 'S256' ||
      searchParams.get('redirect_uri') !== registration.redirectUri || searchParams.get('client_id') !== registration.clientId) return fail(response, 400);
    const code = 'fixture-code-' + state.codes.size;
    state.codes.set(code, challenge);
    response.writeHead(302, { Location: registration.redirectUri + '?' + new URLSearchParams({ code, state:state.mode === 'bad-state' ? 'Z'.repeat(43) : oauthState }) });
    return response.end();
  }
  if (pathname === '/issuer/token' && method === 'POST') {
    const body = new URLSearchParams(await read(request));
    const code = body.get('code');
    const challenge = createHash('sha256').update(body.get('code_verifier') ?? '').digest('base64url');
    if (body.get('grant_type') !== 'authorization_code' || body.get('redirect_uri') !== registration.redirectUri || state.codes.get(code) !== challenge) return fail(response, 400);
    state.codes.delete(code);
    state.calls.push({ method, path:pathname, verifiedPkce:true });
    return json(response, { token_type:'Bearer', access_token:'fixture-' + state.login + '-token', expires_in:state.expires });
  }
  if (pathname.startsWith('/console/assets/')) {
    const name = pathname.split('/').at(-1);
    if (!/^(?:[\w-]+\.(css|js)|symbol-dark-[\w-]{8,}\.svg)$/.test(name)) return fail(response,404);
    const file = readFileSync(new URL('../dist/assets/' + name, import.meta.url));
    const media = name.endsWith('.svg') ? 'image/svg+xml' : name.endsWith('.css') ? 'text/css' : 'text/javascript';
    response.writeHead(200, { 'Content-Type': media });
    return response.end(file);
  }
  if (pathname === '/console' || pathname.startsWith('/console/')) {
    response.writeHead(200, { 'Content-Type':'text/html; charset=utf-8' });
    return response.end(readFileSync(new URL('../dist/index.html', import.meta.url)));
  }
  if (pathname === '/health/ready') return state.mode === 'outage' ? fail(response,503) : json(response,null,204);
  // The portal probes this on a 127.0.0.1 origin. 404 means no local identity, so it offers provider sign-in.
  if (pathname === '/api/v1/local-identity') return fail(response,404);
  if (pathname === '/health/identity-crypto') return json(response,{ policyVersion:1, transportKeyEstablishment:'Classical', tokenSignature:'Classical' });
  if (pathname === '/api/v1/observability/operations' || pathname.startsWith('/api/v1/tasks/')) {
    const reader = request.headers.authorization === 'Bearer ' + 'c'.repeat(64);
    const submitter = request.headers.authorization === 'Bearer ' + 'd'.repeat(64);
    if (!reader && !submitter) return fail(response,401);
    if (method === 'PUT' && !submitter) return fail(response,403);
    if (pathname.endsWith('/operations')) {
      state.telemetryRequests++;
      if (state.mode === 'outage') return fail(response,503);
      return json(response,{ version:1, source:SOURCE, readiness:true, ready:true, freshness:'Current', activeAlerts:1,
        latest, history:[{ ...latest, observedAt:'2026-12-08T07:59:00Z', processCpuCores:.15 },latest],
        timings:[{operation:'fixture.read', samples:3, p50Ms:1.25,p95Ms:4.25,p99Ms:5.25,smallSample:true,coverage:'Retained completed spans'}] });
    }
    const key = pathname.split('/')[4];
    if (pathname.endsWith('/telemetry')) return json(response,{ task:key, operations:[] });
    if (method === 'PUT') state.checks.set(key,{ id:key, state:'queued' });
    return state.checks.has(key) ? json(response,state.checks.get(key),method === 'PUT' ? 202 : 200) : fail(response,404);
  }
  const principal = self(request);
  if (!principal || state.mode === 'expired') return fail(response,401);
  if (pathname === '/api/v1/identity') return json(response,{ principalId:principal, kind:0 });
  if (pathname === '/api/v1/session/workspaces' && method === 'GET') {
    const membership = state.members[principal];
    const permitted = membership && membership.status !== 2 ? [W,B].filter(id => !(id === W && state.revoked)) : [];
    const after = searchParams.get('after') ?? '';
    const limit = Number(searchParams.get('limit') ?? 50);
    const remaining = permitted.filter(id => id > after);
    const entries = remaining.slice(0,limit).map(id => ({id, relation:membership.status === 0 ? 'invited' : 'active',membershipRevision:membership.revision,
      ...(state.manageNames && id===W && membership.status===1 && state.workspaceName ? {displayName:state.workspaceName} : {})}));
    return json(response,{entries,nextAfter:remaining.length > limit ? entries.at(-1).id : null,asOfUtc:stamp});
  }
  const install = principal === ADMIN && state.installationGrant;
  if (pathname === '/api/v1/session/capabilities' && method === 'GET')
    return json(response,{principal,identityKind:'user',authorizationVersion:1,workspace:null,
      installationGrants:install ? ['installation.configuration.read','installation.configuration.plan','installation.finance.read','installation.governance.read','installation.infrastructure.read','installation.observability.read','installation.providers.read',...(state.managedLifecycle ? ['stage','activate','rollback'].map(a => 'installation.configuration.'+a) : []),...(state.discoverModels ? ['installation.providers.discover'] : []),...(state.runtimeHistory?['installation.runtime.read']:[]),...(state.billingReconcile?['installation.finance.reconcile']:[]),...(state.credentialReferences?['installation.credentials.read','installation.credentials.validate']:[]),...(state.financeManaged ? ['installation.finance.manage'] : []),...(state.engineeringGenerations ? ['read','stage','activate','rollback'].map(a => 'installation.engineering.'+a) : [])].map(operation =>
        ({operation,scope:'installation',revision:'b'.repeat(64)})) : []});
  if(pathname==='/api/v1/configuration/workspaces/'+W+'/providers/eligibility'){
    if(principal!==ADMIN || state.revoked || !state.delegateProviders)return fail(response,404);
    const previous=state.providerRestriction;
    const installationRevision='e'.repeat(64),eligibleProviderRefs=['synthetic-registration'];
    if(method==='GET')return json(response,{version:1,workspace:W,revision:previous?.revision??0,installationRevision,
      operation:previous?.operation??null,eligibleProviderRefs,allowedProviderRefs:previous?.allowedProviderRefs??null,
      effectiveProviderRefs:previous?eligibleProviderRefs.filter(p=>previous.allowedProviderRefs.includes(p)):eligibleProviderRefs});
    if(method!=='POST')return fail(response,405);
    const body=JSON.parse(await read(request));
    if(body.expectedInstallationRevision!==installationRevision || body.expectedRevision!==(previous?.revision??0))return fail(response,409);
    if(!Array.isArray(body.allowedProviderRefs) || !body.allowedProviderRefs.every(p=>eligibleProviderRefs.includes(p)))return fail(response,422);
    state.providerRestriction={version:1,workspace:W,revision:body.expectedRevision+1,installationRevision,
      operation:body.operation,allowedProviderRefs:body.allowedProviderRefs};
    return json(response,state.providerRestriction,200);
  }
  if (pathname.startsWith('/api/v1/platform/')) {
    if (!install) return fail(response,403);
    const current = {owner:'deployment',revision:'c'.repeat(64),admissionEnabled:true,dispatchEnabled:false,
      publicationEnabled:false,disabledProviders:['fixture-offline'],restartRequired:true};
    if (pathname.startsWith('/api/v1/platform/engineering/')) {
      if (!state.engineeringGenerations) return fail(response,403);
      const action=pathname.split('/').at(-1), events=state.engineeringEvents;
      const inventory='e'.repeat(64), selections=[W,B].map((generation,i)=>({generation,revision:(i?'b':'a').repeat(64),
        profile:i?'subscription-first':'offline-rehearsal',routing:'deployment-default',execution:'declarative',roles:['author'],
        providers:[{id:'fixture-local',model:null,enabled:!i,funding:'Local',location:'InsideDeployment'}]}));
      const selected=events.findLast(e=>e.action!=='stage')??null;
      if(action==='generations' && method==='GET')return json(response,{owner:'managed',inventory,version:events.length,loadedVersion:0,
        selected,latest:events.at(-1)??null,defaultGeneration:W,runningGeneration:W,rollbackVersions:selected?[0]:[],generations:selections});
      if(!['stage','activate','rollback'].includes(action) || method!=='POST')return fail(response,404);
      const input=JSON.parse(await read(request));
      if(input.expectedVersion!==events.length || input.expectedInventory!==inventory)return fail(response,409);
      const generation=action==='stage'?input.generation:action==='activate'?events[input.sourceVersion-1]?.generation:W;
      const choice=selections.find(g=>g.generation===generation);
      if(!choice)return fail(response,422);
      const event={action,operation:input.operation,actor:principal,version:events.length+1,sourceVersion:input.sourceVersion,inventory,generation,revision:choice.revision};
      events.push(event);return json(response,event,201);
    }
    const events = state.policyEvents, latest = events.at(-1) ?? null;
    const selected = events.findLast(event => event.action !== 'stage') ?? null;
    if (pathname === '/api/v1/platform/configuration/lifecycle' && method === 'GET')
      return json(response,{owner:state.managedLifecycle ? 'managed' : 'deployment',version:events.length,baseRevision:current.revision,
        runningRevision:current.revision,loadedVersion:0,latest,selected,rollbackVersions:selected ? [0] : []});
    const lifecycleAction = pathname.replace('/api/v1/platform/configuration/','');
    if (['stage','activate','rollback'].includes(lifecycleAction) && method === 'POST') {
      if (!state.managedLifecycle) return fail(response,403);
      const input = JSON.parse(await read(request));
      if (input.expectedVersion !== events.length || input.expectedBase !== current.revision) return fail(response,409);
      const value = lifecycleAction === 'stage' ? {...input.proposed,revision:'d'.repeat(64)} :
        lifecycleAction === 'activate' ? events[input.sourceVersion-1]?.value : current;
      if (!value) return fail(response,409);
      const event = {version:events.length+1,operation:input.operation,actor:principal,action:lifecycleAction,sourceVersion:input.sourceVersion,baseRevision:current.revision,value};
      events.push(event);
      return json(response,event,201);
    }
    if(pathname==='/api/v1/platform/finance/ceiling' && method==='POST') {
      if(!state.financeManaged)return fail(response,403);
      const req=JSON.parse(await read(request));
      if(req.account!==W || req.expectedVersion!==state.financialVersion)return fail(response,409);
      if(!/^\d{1,3}(?:\.\d{1,6})?$/.test(req.ceiling) || Number(req.ceiling)>100 || Number(req.ceiling)<10)return fail(response,422);
      state.usdCeiling=req.ceiling;state.financialVersion++;
      return json(response,{account:W,operation:req.operation,version:state.financialVersion,ceiling:req.ceiling},201);
    }
    if (pathname === '/api/v1/platform/configuration/plan' && method === 'POST') {
      const input = JSON.parse(await read(request));
      if (input.expectedRevision !== current.revision) return fail(response,409);
      const changedFields = ['admissionEnabled','dispatchEnabled','publicationEnabled','disabledProviders'].filter(
        key => JSON.stringify(input.proposed[key]) !== JSON.stringify(current[key]));
      return json(response,{version:1,owner:'deployment',current,proposed:{...current,...input.proposed,
        revision:changedFields.length ? 'd'.repeat(64) : current.revision},changedFields,requiresRestart:changedFields.length > 0});
    }
    if(pathname==='/api/v1/platform/billing/reconciliation' && method==='POST' && state.billingReconcile){
      const requestBody=JSON.parse(await read(request));
      if(requestBody.workspace!==W || requestBody.job!==R || requestBody.receipt!==DISPATCH || requestBody.operation!==DISPATCH ||
         requestBody.expectedVersion!==4 || requestBody.reason!=='terminal-receipt')return json(response,{},409);
      return json(response,{status:'Applied',state:'ReconciliationRequired'});
    }
    const refs='/api/v1/platform/credential-references';
    if(pathname.startsWith(refs) && state.credentialReferences){
      const item={ref:'a'.repeat(64),provider:'fixture-custody',mechanism:'gateway-bearer',purposes:['gateway-inference'],recipient:'b'.repeat(64),
        version:'20000000-0000-0000-0000-000000000012',state:'enrolled',upstreamValidity:'unknown',expiresAtUtc:null,qualifiedAtUtc:null,
        routeQualifiedAtUtc:'2026-12-09T09:00:00Z',routeExpiresAtUtc:'2026-12-09T10:00:00Z',receipt:'c'.repeat(64),owner:'deployment'};
      if(pathname===refs && method==='GET')return json(response,{references:[item]});
      if(pathname===refs+'/'+item.ref && method==='GET')return json(response,item);
      if(pathname===refs+'/'+item.ref+'/operations' && method==='POST'){
        const input=JSON.parse(await read(request));
        if(input.action==='validate-selection' && input.expectedVersion===item.version && input.expectedReceipt===item.receipt)
          return json(response,{operation:input.operation,ref:item.ref,version:item.version,receipt:item.receipt,state:'selection-validated'});
      }
      return json(response,{},409);
    }
    if(pathname==='/api/v1/platform/providers/synthetic-registration/models' && method==='POST' && state.discoverModels){
      if((await read(request)).length) return fail(response,400);
      return json(response,{provider:'synthetic-registration',models:[{id:'fixture/model',model:'fixture-v1'}],hasMore:false});
    }
    if (method !== 'GET') return fail(response,404);
    if(pathname==='/api/v1/platform/infrastructure')return json(response,{version:1,owner:'deployment',revision:'b'.repeat(64),
      execution:{state:'configured',mechanism:'declarative',parallelAuthor:false,workerSlots:2,source:'deployment',topology:'worker',
        requiredHostOs:null,guestOs:null,containment:'declarative-checks',hostLocation:null,memoryLimitBytes:null},
      observed:{operatingSystem:'linux',processArchitecture:'Arm64',osArchitecture:'Arm64',logicalProcessors:6,process64Bit:true,observedAtUtc:stamp},
      readiness:{state:'unverified',maintenanceEvidence:null}});
    if (pathname === '/api/v1/platform/governance/rules') return json(response,{policyVersion:1,
      rules:'tenant-isolation credential-isolation financial-integrity containment test-integrity publication-authorization audit-integrity privileged-exception-integrity'.split(' ').map(rule=>({rule,version:1,exceptionEligible:false,consequence:'Synthetic protection for '+rule}))});
    if (pathname === '/api/v1/platform/governance') return json(response,{decisions:[{request:R,rule:'DeploymentControls',outcome:'Allowed',
      observedAtUtc:stamp,policyDigest:'b'.repeat(64),artifactDigest:null}],hasMore:false,source:'retained-operational-events'});
    if (pathname === '/api/v1/platform/finance') return json(response,{accounts:[{id:CONNECTION,resource:'MonetarySpend',currency:'EUR',
      quotaWindow:null,ceiling:'987654321098765432.125',consumed:'21.09',reserved:'0.10',startsAt:null,endsAt:null,declaredCeiling:'987654321098765432.125',version:0,managed:false},
      ...(state.financeManaged?[{id:W,resource:'PrepaidDebit',currency:'USD',quotaWindow:null,ceiling:state.usdCeiling,declaredCeiling:'100',
        consumed:'10',reserved:'0',startsAt:null,endsAt:null,version:state.financialVersion,managed:true}]:[])].sort((a,b)=>a.id.localeCompare(b.id)),nextAfter:null,observedAtUtc:stamp});
    if(pathname==='/api/v1/platform/runtime' && method==='GET' && state.runtimeHistory)return json(response,{
      state:'retained',sampleIntervalSeconds:5,timings:[{operation:'Routing',samples:2,minMs:0.5,maxMs:4.25,sumMs:4.75,p50Ms:0.5,p95Ms:4.25,p99Ms:4.25,coverage:'Retained completed spans',smallSample:true}],samples:[{observedAtUtc:'2026-12-09T10:05:00Z',cpuCores:null,residentBytes:1024,queued:0,running:1,reconciliation:null},
        {observedAtUtc:'2026-12-09T10:05:05Z',cpuCores:0.125,residentBytes:2048,queued:2,running:0,reconciliation:1}]});
    if (pathname === '/api/v1/platform/providers') return json(response,{providers:[{id:'synthetic-registration', enabled:true,
      configuredModel:null, discoveryEnabled:state.discoverModels, modelDiscovery:state.discoverModels?'Supported':'Unsupported', funding:'Local', location:'InsideDeployment'}]});
    if (pathname === '/api/v1/platform/configuration') return json(response,current);
    if (pathname === '/api/v1/platform/observability') return json(response,{observedAtUtc:stamp,ready:true,
      measurement:{observedAt:stamp,residentBytes:2048,processCpuCores:null,readyWorkers:2,busyWorkers:0,databaseHealth:'Healthy'}});
    return fail(response,404);
  }
  const parts = pathname.split('/').slice(4);
  const [workspace, resource, a, b, c, d, e, f] = parts;
  if (resource === 'membership') {
    if (state.revoked && workspace === W || ![W,B].includes(workspace) || !state.members[principal] || state.members[principal].status === 2) return fail(response,404);
    return json(response,{ workspace, principal, ...state.members[principal], role: workspace === B ? 0 : state.members[principal].role });
  }
  if (pathname.endsWith('/clarification/answer') && method === 'POST') {
    const body = JSON.parse(await read(request));
    if (principal !== USER || body.version !== 3 || body.scope.task !== T || body.scope.revision !== REV || body.scope.workspace !== W ||
      pathname.split('/')[4] !== R || !state.questions || !body.values?.intent) return fail(response,409);
    state.calls.push({ method, path:pathname, body });
    state.questions = false;
    return json(response,{ state:'Queued' });
  }
  if (!['/api/v1/workspaces/' + W, '/api/v1/workspaces/' + B].some(path => pathname.startsWith(path + '/'))) return fail(response,404);
  if (state.revoked && workspace === W) return fail(response,404);
  const admin = principal === ADMIN && workspace === W && state.members[principal].role === 1;
  const adminOnly = ['members','membership-history','work-sources','reconciliation','funding-allowances'].includes(resource) ||
    resource === 'observability' && !['self-financial','tasks','runs'].includes(a) ||
    resource === 'reports' && a === 'aggregate' || resource === 'activity' && !a;
  if (adminOnly && !admin) return fail(response,404);
  state.calls.push({ method, path:pathname, query:Object.fromEntries(searchParams) });
  if (resource === 'invitations' && a === 'accept' && method === 'POST') {
    const member = state.members[principal];
    if (member.status !== 0 || member.revision !== Number(searchParams.get('revision'))) return fail(response,409);
    member.status = 1;
    member.revision++;
    return json(response,null,204);
  }
  if (resource === 'backlog' && !a) {
    if (state.mode === 'outage') return fail(response,503);
    if (state.mode === 'oversized') {
      response.writeHead(200, { 'Content-Type':'application/json' });
      return response.end('["' + 'x'.repeat(1_100_000) + '"]');
    }
    if (state.mode === 'malformed') { response.writeHead(200, { 'Content-Type':'application/json' }); return response.end('['); }
    if (state.mode === 'redirect') { response.writeHead(302,{Location:origin + '/__fixture/state'}); return response.end(); }
    if (state.mode === 'limited') return fail(response,429);
    const list = [exposeTask(workspace), ...Array.from({ length: state.mode === 'large' ? 69 : 0 }, (_, index) => exposeTask(workspace,index + 1))];
    const after = searchParams.get('after');
    const start = after ? list.findIndex(item => item.id === after) + 1 : 0;
    return json(response,list.slice(start,start + Number(searchParams.get('limit') ?? 50)));
  }
  if (resource === 'backlog' && a === T && !b) return json(response,exposeTask(workspace));
  if (resource === 'backlog' && a === T && b === 'assignment' && method === 'PUT') {
    if (!admin || searchParams.get('revision') !== REV) return fail(response,409);
    state.assignment = { owner:searchParams.get('owner'), delegate:searchParams.get('delegatePrincipal') };
    return json(response,null,204);
  }
  if (resource === 'runs' || resource === 'backlog' && b === 'runs' && !c) return json(response,runs(workspace,principal));
  if (resource === 'questions') return json(response,state.questions && principal === USER ? [{ run:R, task:T, version:3,
    scope:{ workspace,task:T,revision:REV }, gaps:[{ key:'intent', question:'Confirm the permitted approach' }] }] : []);
  if (resource === 'backlog' && a === T && b === 'runs' && c) {
    const binding = runs(workspace,principal).find(item => item.id === c);
    if (!d && method === 'POST') {
      if (!['Analyze','Assist','Build'].includes(searchParams.get('mode')) || binding) return fail(response,409);
      const entry = { id:c, task:T, requester:principal, workspace, revision:REV, mode:searchParams.get('mode'), state:'Queued', enqueuedAt:stamp };
      state.runs.push(entry);
      return json(response,entry,202);
    }
    if (!binding) return fail(response,404);
    if (!d) return json(response,binding);
    if (d === 'graph') return json(response,{ revision:REV, stages });
    if (d === 'output') return json(response,{ run:c, content:'Synthetic engineering output' });
    if (d === 'history') return json(response,[{ id:c,kind:'Registered',version:1,recordedAt:stamp,actor:null,revision:REV }]);
    if ((d === 'continue' || d === 'cancel') && method === 'POST') {
      if (binding.state === 'Cancelled') return fail(response,409);
      const next = d === 'cancel' ? 'Cancelled' : 'Queued';
      state.runTransitions[c] = next;
      const admitted = state.runs.find(item => item.id === c);
      if (admitted) admitted.state = next;
      return json(response,{ state:next });
    }
    if (d === 'candidate' && e === 'review') return json(response,{ diff:'+ fixture result\n- old result', reportDigest:REPORT,
      evidence:{ run:c, taskRevision:REV, diffDigest:DIFF, baseRevisions:{ fixture:'base-commit' } } });
    if (d === 'candidate' && e === 'publication') {
      if (!f) return json(response,{ digest:DIGEST, manifest:{ workspace, task:T, run:c, taskRevision:REV, diffDigest:DIFF,
        reportDigest:state.mode === 'stale' ? DIGEST : REPORT, git:{ repositoryKey:'fixture', baseCommit:'base-commit' } } });
      const operation = parts[8];
      if (f !== DIGEST) return fail(response,409);
      if (operation === 'approve' && method === 'POST') {
        if (state.mode === 'approval-conflict') return fail(response,409);
        state.approval = true;
        return json(response,null,204);
      }
      if (operation === 'publish' && method === 'POST') {
        if (!state.approval || state.published) return fail(response,409);
        state.published++;
        return state.mode === 'unknown-publish' ? fail(response,503) : json(response,{ draft:'fixture-draft', status:'Created' });
      }
      if (operation === 'reconcile' && method === 'POST') return json(response,{ status:state.published ? 'Existing' : 'Unresolved', draft:state.published ? 'fixture-draft' : null });
    }
  }
  if (resource === 'balance' || resource === 'members' && b === 'balance') return json(response,{ version:state.creditVersion, balance:{ availableUsd:state.credit, hardCeilingUsd:10, reservedUsd:1.5 } });
  if (resource === 'activity' || resource === 'members' && b === 'activity') return json(response,{ fromUtc:searchParams.get('fromUtc'),toUtc:searchParams.get('toUtc'),modes:[{ mode:0,distinctCompleted:3 }], knownSettledUsd:2.25 });
  if (resource === 'members' && !a) return json(response,Object.entries(state.members).map(([principal,value])=>({workspace,principal,...value})).sort((a,b)=>a.principal.localeCompare(b.principal)));
  if (resource === 'membership-history') return json(response,Object.entries(state.members).map(([principal,value])=>({membership:{workspace,principal,...value}, actor:ADMIN, recordedAt:stamp})));
  if (resource === 'members' && ['role','disabled','invitation'].includes(b) && method === 'PUT') {
    const existing = state.members[a];
    if (Number(searchParams.get('revision')) !== (existing?.revision ?? 0)) return fail(response,409);
    state.members[a] = { role:b === 'role' ? Number(searchParams.get('role') === 'Administrator') : existing?.role ?? 0,
      revision:(existing?.revision ?? 0) + 1, status:b === 'disabled' ? 2 : b === 'invitation' ? 0 : 1 };
    return json(response,null,204);
  }
  if (resource === 'members' && b === 'credit-adjustments' && method === 'POST') {
    const body = JSON.parse(await read(request));
    if (body.version !== state.creditVersion || state.mode === 'credit-conflict') return fail(response,409);
    const before = state.credit;
    if (body.change === 0 || body.change === 1) state.credit += body.usd;
    if (body.change === 2) state.credit -= body.usd;
    state.creditVersion++;
    return json(response,{ version:state.creditVersion, before:{ availableUsd:before }, after:{ availableUsd:state.credit } });
  }
  if (resource === 'funding-allowances' && method === 'PUT') {
    state.funding.push(Object.fromEntries(searchParams));
    return json(response,null,204);
  }
  if (resource === 'work-sources') {
    if (!a) return json(response,[{ connection:CONNECTION,container:'fixture/repository',enabled:true,version:1,mappingVersion:state.mappingVersion,availability:'Visible',freshUntil:stamp }]);
    if (!b) return json(response,{ availability:'Visible', version:1 });
    if (b === 'mappings') return json(response,state.mapping ? [{ account:'fixture-user', principal:state.mapping }] : []);
    if (b === 'history') return json(response,[{account:'fixture-user', actor:ADMIN, recordedAt:stamp}]);
    if (b === 'sync' && method === 'POST') { state.sourceSync++; return json(response,{ more:false,unavailable:false }); }
    if (b === 'mapping' && method === 'PUT') {
      if (Number(searchParams.get('version')) !== state.mappingVersion) return fail(response,409);
      state.mapping = searchParams.get('verifiedPrincipal');
      state.mappingVersion++;
      return json(response,null,204);
    }
  }
  if (resource === 'reconciliation') {
    if (!a) return json(response,state.recordedReceipt ? [] : [{job:R,dispatch:DISPATCH,version:4,reason:'ExternalOutcomeUnknown'}]);
    if (a === R && b === 'receipts' && c === DISPATCH && Number(searchParams.get('version')) === 4 && !state.recordedReceipt) {
      state.recordedReceipt = true;
      return json(response,{ status:'Applied',state:'Completed' });
    }
    return fail(response,409);
  }
  if (resource === 'settings' && workspace === W && state.manageNames) {
    if (!a && method==='GET') return json(response,{workspace,revision:state.labelRevision,policyRevision:DIGEST,
      ownership:'managed',...(state.workspaceName ? {displayName:state.workspaceName} : {})});
    if (a==='display-name' && method==='POST' && admin) {
      const input=JSON.parse(await read(request));
      if (input.expectedPolicy!==DIGEST || input.expectedRevision!==state.labelRevision) return fail(response,409);
      state.workspaceName=input.displayName;state.labelRevision++;
      return json(response,{workspace,revision:state.labelRevision,operation:input.operation},201);
    }
    return fail(response,404);
  }
  if(resource==='self' && a==='provider-evidence'){
    if(workspace!==W || principal!==USER || searchParams.get('task')!==T || searchParams.get('run')!==R)return fail(response,404);
    return json(response,{workspace:W,task:T,run:R,rows:[{job:R,dispatch:DISPATCH,provider:'fixture-worker',model:null,modelRevision:null,
      providerOutcome:'Succeeded',observedAtUtc:stamp}],watermark:stamp,coverage:'operational-window-personal-run-provider-evidence',
      suppression:'unattributed-and-other-recipients-excluded',nextAfter:null});
  }
  if (resource === 'self' && a==='unresolved') {
    if(workspace!==W || principal!==USER || searchParams.get('task')!==T || searchParams.get('run')!==R)return fail(response,404);
    return json(response,{workspace:W,task:T,run:R,rows:state.recordedReceipt?[]:[{job:R,dispatch:DISPATCH,version:4,
      reason:'UncertainDispatch',openedAtUtc:stamp}],watermark:stamp,coverage:'current-personal-run-dispatches',
      suppression:'unattributed-and-other-recipients-excluded',nextAfter:null});
  }
  if (resource === 'self' && a === 'governance') {
    if (workspace !== W || principal !== USER || searchParams.get('task') !== T || searchParams.get('run') !== R) return fail(response,404);
    return json(response,{workspace:W,task:T,run:R,coverage:'operational-window-personal-run-decisions',
      suppression:'unattributed-and-other-recipients-excluded',watermark:stamp,nextAfter:null,
      rows:[{request:DISPATCH,rule:'DispatchAuthority',outcome:'Unconfirmed',observedAtUtc:stamp}]});
  }
  if (resource === 'observability') {
    if (a === 'incidents') {
      if (!b) return json(response,[{rule:RULE,revision:state.incidentRevision,policyVersion:1,state:state.incident,severity:2,evaluatedAt:stamp}]);
      if (c === 'history') return json(response,[{state:'Open',recordedAt:stamp},{state:state.incident,revision:state.incidentRevision}]);
      if (c === 'ack' && method === 'POST' && Number(searchParams.get('revision')) === state.incidentRevision) {
        state.incident = 'Acknowledged';
        state.incidentRevision++;
        return json(response,null,204);
      }
      return fail(response,409);
    }
    if (a === 'policies') {
      if (!b) return json(response,[state.policy]);
      if (c === 'versions') return json(response,Number(searchParams.get('after') ?? 0) >= state.policy.version ? [] : [{ actor:ADMIN,recordedAt:stamp,policy:state.policy }]);
      if (method === 'POST') {
        state.policy = JSON.parse(await read(request));
        return json(response,null,204);
      }
    }
    if (a === 'notifications') return json(response,[{rule:RULE,state:'Delivered',recordedAt:stamp}]);
    if (a === 'runs') return json(response,{runs:runs(workspace,principal).map(row => ({ ...row, run:row.id })),nextAfter:null});
    if (a === 'tasks' && b === T && c === 'runs' && runs(workspace,principal).some(row => row.id === d)) return json(response,{
      version:1, source:SOURCE, workspace,task:T,run:d, revision:REV, state:'Completed', stages, elapsedMs:120, timings:[
        {job:d,admittedAt:stamp,terminalAt:'2026-12-08T08:00:00.120Z',elapsedMs:120},
        {job:DISPATCH,admittedAt:'2026-12-08T08:00:00.020Z',terminalAt:'2026-12-08T08:00:00.110Z',elapsedMs:90}],
      effects:[{ role:'author', funding:'Local', actualUsd:null }],reviews:[],spans:[],retainedSpans:0,
      candidate:{diffDigest:DIFF,checks:[{name:'verify',exitCode:0}]},events:[{sequence:3, kind:'Admitted'}], nextAfter:null });
    const from = searchParams.get('from'), until = searchParams.get('until');
    if (!from || !until) return fail(response,400);
    let data = finance();
    if (a === 'execution') data = { workflows:4, eligibleQueuedJobs:2, pendingClarification:1, unresolvedEffects:1,
      admissionsByUtcDay:[{ day:'2026-12-07',admissions:3 }], workflowStates:[{ state:'Running',count:2 }] };
    if (a === 'quality') data = { suppressed:state.mode === 'suppressed', metrics:[{metric:'Verification',numerator:7,denominator:8,value:.875}], trends:[
      { admissionDayUtc:'2026-12-07', suppressed:state.mode === 'suppressed', verified:7 }] };
    if (a === 'providers') data = [
      {cohort:DIGEST,provider:'fixture-local',model:'fixture-v2',modelRevision:'v2-test',attempts:8,unknown:0,p50Ms:46,p95Ms:101,verified:7},
      {cohort:DIGEST,provider:'fixture-metered',model:'fixture-v3',modelRevision:'v3-test',attempts:8,unknown:1,p50Ms:51,p95Ms:108,verified:6},
    ].filter(row => !searchParams.get('provider') || row.provider === searchParams.get('provider'));
    return json(response,{version:1,workspace,view:a,source:SOURCE,coverage:'Fixture coverage',fromUtc:from+'T00:00:00Z',untilUtc:until+'T00:00:00Z',asOfUtc:stamp,data});
  }
  if (resource === 'reports') {
    if (a === 'tasks' && b === T) {
      if (c === 'outcomes' && method === 'POST') {
        const body = JSON.parse(await read(request));
        if (body.expectedRevision !== state.reviewed.length || body.run !== R || body.candidateDigest !== DIFF || body.reportDigest !== REPORT) return fail(response,409);
        state.reviewed.push(body);
        return json(response,{ status:'Recorded',revision:state.reviewed.length });
      }
      return json(response,{revision:state.reviewed.length,outcomes:state.reviewed,runs:[{run:R,taskRevision:REV,mode:'Build',candidateDigest:DIFF,reportDigest:REPORT}]});
    }
    if (a === 'self' && b === 'financial') return json(response,{ costPerAcceptedTaskUsd:2.25, accepted:1, coverage:'Complete' });
    const week = searchParams.get('week');
    const subject = a === 'aggregate' ? null : a === 'members' ? b : principal;
    const scope = a === 'members' ? 'member' : a;
    if (state.mode === 'suppressed') return json(response,{ scope, subject, state:'suppressed', report:null });
    if (!week) return fail(response,400);
    const start = new Date(week + 'T00:00:00Z');
    const until = new Date(+start + 7 * 86_400_000);
    return json(response,{ state:'current',scope,subject, report:{ workspace, fromUtc:start.toISOString(),toUtc:until.toISOString(),asOfUtc:stamp,
      coverage:'Synthetic fixture', adoption:{ activeHumans:6,eligibleHumans:8,repeatActiveHumans:5,repeatEligibleHumans:7 },
      outcomes:{accepted:8,admitted:10,open:1,rejected:1,cancelled:0}, metering:{tokensPerAcceptedTask:state.mode === 'partial' ? null : 12000,knownAttempts:8,expectedAttempts:8},
      suggestions:[],tasks:[{task:T}] } });
  }
  return fail(response,404);
}
const server = createServer({ key:readFileSync(key), cert:readFileSync(cert) });
server.on('request', (request,response) => {
  void serve(request,response).catch(error => {
    console.error('Synthetic fixture failed:', error.code ?? error.name);
    if (!response.headersSent) fail(response,500); else response.destroy();
  });
});
server.once('error', error => { console.error(error.code); rmSync(root,{recursive:true,force:true}); process.exitCode = 1; });
server.listen(port,'127.0.0.1',() => console.log('Synthetic fixture listening on ' + origin));
for (const signal of ['SIGINT','SIGTERM']) process.on(signal, () => {
  server.close(() => { rmSync(root,{recursive:true,force:true}); process.exitCode = 0; });
  server.closeAllConnections();
});
