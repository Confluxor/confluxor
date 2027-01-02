import { expect, test, type APIRequestContext, type ConsoleMessage, type Page, type Route } from '@playwright/test';
import AxeBuilder from '@axe-core/playwright';

const W = '00000000-0000-0000-0000-000000000001';
const B = '00000000-0000-0000-0000-000000000002';
const T = '00000000-0000-0000-0000-000000000010';
const RUN = '00000000-0000-0000-0000-000000000020';
const DISPATCH = '00000000-0000-0000-0000-000000000070';
const USER = '00000000-0000-0000-0000-000000000030';
const ADMIN = '00000000-0000-0000-0000-000000000040';
const MANIFEST = 'a'.repeat(64);
const engineer = '/console/user/' + W + '/';
const admin = '/console/admin/' + W + '/';

async function fixture(request: APIRequestContext, data: Record<string, string | boolean | number>) {
  expect((await request.post('/__fixture/control',{ data })).ok()).toBeTruthy();
}
async function state(request: APIRequestContext) { return (await request.get('/__fixture/state')).json(); }
async function signIn(page: Page, route: string, request: APIRequestContext, identity = 'engineer') {
  await fixture(request,{login:identity});
  await page.goto(route);
  await page.getByRole('button',{ name:'Sign in', exact:true }).click();
  await expect(page.getByRole('button',{ name:'Sign in', exact:true })).toHaveCount(0);
}
async function confirm(page: Page, name: string) {
  await page.getByRole('button',{ name, exact:true }).click();
  await page.getByRole('dialog',{ name, exact:true }).getByRole('button',{ name:'Confirm', exact:true }).click();
}
async function a11y(page: Page) {
  const findings = await new AxeBuilder({ page }).withTags(['wcag2a','wcag2aa','wcag21a','wcag21aa','wcag22aa']).analyze();
  expect(findings.violations.filter(item => item.impact === 'critical' || item.impact === 'serious')).toEqual([]);
}
const errors = new WeakMap<Page,string[]>();
const expectedRefusals = new WeakMap<Page,Set<string>>();
const blockedRedirectConsole = new WeakMap<Page,{ path: string; observed: boolean }>();
const browserGuessedIcon = new WeakMap<Page, { notices: number; requests: number }>();
function firefoxGuessedIcon(message: ConsoleMessage, iconURL: string) {
  const loader = 'resource:///modules/FaviconLoader.sys.mjs';
  const { url, lineNumber, columnNumber } = message.location();
  return message.type() === 'error' && url === loader && lineNumber === 232 && columnNumber === 20 &&
    message.text() === `[JavaScript Error: "Content-Security-Policy: The page’s settings blocked the loading of a resource (img-src) at ${iconURL} because it violates the following directive: “default-src 'none'”" {file: "${loader}" line: 232}]`;
}
test.beforeEach(async ({ page, context, request, browserName, baseURL }) => {
  await fixture(request,{reset:true});
  const problems: string[] = [];
  errors.set(page,problems);
  expectedRefusals.set(page,new Set());
  page.on('pageerror',error => problems.push(error.message));
  const iconURL = browserName === 'firefox' && baseURL ? new URL('/favicon.ico',baseURL) : undefined;
  const iconEvidence = iconURL ? { notices:0, requests:0 } : undefined;
  if (iconEvidence && iconURL) {
    browserGuessedIcon.set(page,iconEvidence);
    context.on('request', request => {
      const requested = new URL(request.url());
      if (requested.origin === iconURL.origin && requested.pathname === iconURL.pathname)
        iconEvidence.requests++;
    });
  }
  const recordConsole = (message: ConsoleMessage) => {
    if (message.type() !== 'error') return;
    // The pinned Firefox browser can report its own guessed favicon during issuer navigation.
    if (iconEvidence && iconURL && firefoxGuessedIcon(message,iconURL.href)) {
      iconEvidence.notices++;
      return;
    }
    const location = message.location().url;
    const samePage = !iconEvidence || message.page() === page;
    const redirect = samePage ? blockedRedirectConsole.get(page) : undefined;
    // Chromium reports the deliberately refused redirect at the attempted Location rather than at the original fetch.
    if (redirect && !redirect.observed && message.text() === 'Failed to load resource: net::ERR_FAILED' &&
        location === new URL(redirect.path, page.url()).href) {
      redirect.observed = true;
      return;
    }
    if (!/status of (400|401|403|404|409|422|429|503)/.test(message.text()) &&
      !(samePage && location && expectedRefusals.get(page)?.has(new URL(location).pathname))) problems.push(message.text());
  };
  if (iconEvidence) context.on('console',recordConsole);
  else page.on('console',recordConsole);
  page.on('requestfailed',request => {
    const path = new URL(request.url()).pathname;
    if (!/ERR_ABORTED|Cancelled|NS_BINDING_ABORTED|interrupted|Load request cancelled|redirect/i.test(request.failure()?.errorText ?? '') &&
      !expectedRefusals.get(page)?.has(path) && path !== '/issuer/authorize') problems.push('Unexpected request failure: ' + path);
  });
});
test.afterEach(async ({ page,request }, info) => {
  const icon = browserGuessedIcon.get(page);
  if (icon) {
    expect((await state(request)).faviconRequests).toBe(0);
    expect(icon.requests).toBe(0);
    if (icon.notices) info.annotations.push({type:'firefox-browser-guessed-favicon',description:String(icon.notices)});
  }
  expect(errors.get(page)).toEqual([]);
});

test('@critical @responsive engineer sign-in, search, literal evidence and sign-out', async ({ page,request }) => {
  await signIn(page, engineer + 'tasks', request);
  await expect(page.getByRole('heading',{name:'My work',exact:true})).toBeVisible();
  expect((await state(request)).calls.filter((item: {verifiedPkce?:boolean}) => item.verifiedPkce)).toHaveLength(1);
  await page.getByRole('searchbox').fill('missing');
  await expect(page.getByText('No records in the selected scope.')).toBeVisible();
  await page.getByRole('searchbox').fill('scheduled');
  await page.getByRole('link',{name:'Open ENG-38'}).click();
  await expect(page.getByText('<img src=x onerror="window.untrusted=true">',{exact:true})).toBeVisible();
  await expect(page.locator('main img')).toHaveCount(0);
  await expect(page.getByRole('heading',{ name:'Restore scheduled build' })).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  await page.getByRole('button',{name:'Sign out'}).click();
  await expect(page.getByRole('button',{name:'Sign in',exact:true})).toBeVisible();
  await expect(page.getByText('Restore scheduled build',{exact:true})).toHaveCount(0);
  expect(await page.evaluate(() => [window.localStorage.length,window.sessionStorage.length])).toEqual([0,0]);
});
test('@critical direct navigation cannot grant workspace or platform authority', async ({ page,request }) => {
  await signIn(page,admin+'members',request);
  await expect(page.getByRole('heading',{ name:'Workspace administration denied' })).toBeVisible();
  await expect(page.getByRole('link',{name:'Members & access'})).toHaveCount(0);
  expect((await state(request)).calls.some((item: {path:string}) => item.path.endsWith('/members'))).toBe(false);
  expect((await request.get('/api/v1/workspaces/'+W+'/members',{headers:{Authorization:'Bearer fixture-engineer-token'}})).status()).toBe(404);
  expect((await request.get('/api/v1/observability/operations',{headers:{Authorization:'Bearer fixture-admin-token'}})).status()).toBe(401);
  await page.goto('/console/platform/operations');
  await expect(page).toHaveURL(/\/console\/admin$/);
  await expect(page.getByRole('button',{name:'Sign in',exact:true})).toBeVisible();
  await expect(page.getByLabel('Management credential')).toHaveCount(0);
  await expect(page.getByText('Resident memory',{exact:true})).toHaveCount(0);
});
test('@critical clarification binds current scope and unlocks only its current run', async ({ page,request }) => {
  await signIn(page,engineer+'clarifications',request);
  await page.getByRole('button',{name:'Review questions'}).click();
  await page.getByLabel('Confirm the permitted approach').fill('Keep the requested scope.');
  await page.getByRole('button',{name:'Submit scoped answers'}).press('Enter');
  await expect(page.getByText('Clarification response recorded.',{exact:false})).toBeVisible();
  const commands = (await state(request)).calls.filter((item: {path:string}) => item.path.endsWith('/clarification/answer'));
  expect(commands).toHaveLength(1);
  expect(commands[0].body).toEqual({version:3,scope:{workspace:W,task:T,revision:'fixture-source-17'},values:{intent:'Keep the requested scope.'}});
  expect((await state(request)).questions).toBe(false);
});
for (const mode of ['Analyze','Assist','Build']) test('start ' + mode + ' binds task and generates a single run receipt', async ({ page,request }) => {
  await signIn(page,engineer+'tasks/'+T,request);
  await page.getByLabel('Execution mode').selectOption(mode);
  await confirm(page,'Start '+mode);
  await expect(page.getByRole('heading',{name: mode+' run',exact:true})).toBeVisible();
  expect((await state(request)).runs).toMatchObject([{workspace:W,task:T,mode,revision:'fixture-source-17'}]);
});
test('@critical graph and timing bind actual retained evidence', async ({ page,request }) => {
  await signIn(page,engineer+'runs/'+T+'/'+RUN,request);
  await expect(page.getByRole('heading',{name:'Investigation evidence'})).toBeVisible();
  await expect(page.getByRole('region',{name:'Investigation evidence'})).toContainText('120');
  await page.getByRole('link',{name:'review NotRun evidence',exact:true}).click();
  await expect(page.locator('#stage-evidence')).toContainText('fixture-reviewer');
  await expect(page.getByRole('table',{name:'Stage execution and funding'})).toContainText('NotRun');
  await page.getByRole('button',{name:'Engineering output'}).click();
  await expect(page.getByText('Synthetic engineering output')).toBeVisible();
  await page.getByRole('button',{name:'Run history',exact:true}).click();
  await page.getByRole('button',{name:'Read history in pages'}).click();
  await expect(page.getByText('Registered · 2026-12-08T08:00:00Z')).toBeVisible();
});
async function review(page: Page) {
  await page.getByRole('button',{name:'Candidate & publication'}).click();
  await page.getByRole('button',{name:'Load candidate and manifest'}).click();
}
test('@critical approval binds exact evidence, publication is separate and reconciliation finds one effect', async ({ page,request }) => {
  await signIn(page,engineer+'runs/'+T+'/'+RUN,request);
  await review(page);
  const reviewPanel = page.getByRole('region',{name:'Candidate review and draft publication',exact:true});
  const manifest = reviewPanel.locator('details').filter({has:page.getByText('Exact publication manifest',{exact:true})});
  await expect(manifest.getByRole('code').filter({hasText:new RegExp('^' + MANIFEST + '$')})).toBeVisible();
  await expect(page.getByRole('button',{name:'Approve exact manifest'})).toBeDisabled();
  await page.getByRole('checkbox',{name:/I reviewed this exact manifest/}).check();
  await page.getByRole('button',{name:'Approve exact manifest'}).click();
  await expect(page.getByText('Exact manifest approved.',{exact:false})).toBeVisible();
  expect(await state(request)).toMatchObject({approval:true,published:0});
  await fixture(request,{mode:'unknown-publish'});
  await confirm(page,'Publish approved draft');
  await expect(page.getByText('Publication may be unresolved.',{exact:false})).toBeVisible();
  await expect(page.getByRole('button',{name:'Publish approved draft'})).toBeDisabled();
  await page.getByRole('button',{name:'Check for existing draft'}).click();
  await expect(page.getByText('fixture-draft',{exact:true})).toBeVisible();
  expect((await state(request)).published).toBe(1);
});
test('mismatched and stale approvals cannot publish', async ({ page,request }) => {
  await fixture(request,{mode:'stale'});
  await signIn(page,engineer+'runs/'+T+'/'+RUN,request);
  await review(page);
  await expect(page.getByRole('alert')).toContainText('Review evidence changed');
  await fixture(request,{mode:'approval-conflict'});
  await page.getByRole('button',{name:'Load candidate and manifest'}).click();
  await page.getByRole('checkbox',{name:/I reviewed this exact manifest/}).check();
  await page.getByRole('button',{name:'Approve exact manifest'}).click();
  await expect(page.getByRole('alert')).toContainText('Stale revision');
  await expect(page.getByRole('button',{name:'Publish approved draft'})).toBeDisabled();
  expect(await state(request)).toMatchObject({approval:false,published:0});
});
test('reviewed outcome confirmation and correction bind the current evidence without publishing', async ({ page,request }) => {
  await signIn(page,engineer+'tasks/'+T,request);
  await page.getByRole('button',{name:'Load outcome history'}).click();
  const scope = page.getByRole('region',{name:'Reviewed outcome',exact:true});
  async function submit(disposition: string, prior?: string) {
    await scope.getByLabel('Reviewed run').selectOption(RUN);
    if (prior) await scope.getByLabel('Earlier outcome to supersede').selectOption(prior);
    await scope.getByLabel('Disposition').selectOption(disposition);
    if (!prior) await scope.getByLabel('Material rework',{exact:true}).check();
    await expect(scope.getByRole('button',{name:'Record reviewed outcome'})).toBeDisabled();
    await scope.getByLabel('I reviewed this exact run and outcome.').check();
    await scope.getByRole('button',{name:'Record reviewed outcome'}).click();
    await expect(scope.getByRole('table',{name:'Current outcomes'})).toContainText(disposition);
  }
  await submit('Accepted');
  const prior = (await state(request)).reviewed[0].operation;
  await submit('Rejected',prior);
  expect((await state(request)).reviewed).toMatchObject([
    { expectedRevision:0, run:RUN, disposition:'Accepted', materialRework:true },
    { expectedRevision:1, run:RUN, disposition:'Rejected', materialRework:true, supersedes:prior }]);
  expect((await state(request)).published).toBe(0);
});
test('@critical workspace credit edit shows before and after and sends exact version once', async ({ page,request }) => {
  await signIn(page,admin+'members',request,'admin');
  await page.getByRole('row').filter({hasText:USER}).getByRole('button',{name:/Manage member/}).click();
  await page.getByLabel('Amount in USD').fill('2.25');
  await page.getByLabel('Reason',{exact:true}).fill('Fixture allowance adjustment');
  await confirm(page,'Apply versioned credit change');
  await expect(page.getByRole('heading',{name:'Credit before and after'})).toBeVisible();
  await expect(page.getByRole('region',{name:'Versioned member credit'})).toContainText('7.25');
  expect(await state(request)).toMatchObject({credit:7.25,creditVersion:3});
});
test('membership roles and source account mapping persist in the fixture backend', async ({ page,request }) => {
  await signIn(page,admin+'members',request,'admin');
  await page.getByRole('row').filter({hasText:USER}).getByRole('button',{name:/Manage member/}).click();
  await confirm(page,'Change role');
  await expect(page.getByRole('row').filter({hasText:USER})).toContainText('Administrator');
  expect((await state(request)).members[USER]).toMatchObject({role:1,revision:2});
  await page.getByRole('link',{name:'Work sources',exact:true}).click();
  await page.getByRole('button',{name:'Manage fixture/repository'}).click();
  await page.getByRole('button',{name:'Edit mapping'}).click();
  await page.getByLabel('Verified workspace principal').selectOption(ADMIN);
  await confirm(page,'Save versioned mapping');
  await expect(page.getByRole('table',{name:'Verified account mappings'})).toContainText(ADMIN);
  await confirm(page,'Synchronize source');
  await expect.poll(async () => (await state(request)).sourceSync).toBe(1);
  expect(await state(request)).toMatchObject({mappingVersion:2,mapping:ADMIN});
});
test('@critical incident acknowledgement and exact receipt resolution retain evidence', async ({ page,request }) => {
  await signIn(page,admin+'incidents',request,'admin');
  await page.getByRole('button',{ name:/Inspect incident/ }).click();
  await expect(page.getByText('QueueAgeSeconds',{exact:true})).toBeVisible();
  await confirm(page,'Acknowledge incident');
  await expect(page.getByRole('table',{name:'Workspace incidents'})).toContainText('Acknowledged');
  expect(await state(request)).toMatchObject({incident:'Acknowledged',incidentRevision:2});
  await page.getByRole('link',{name:'Recovery',exact:true}).click();
  await page.getByRole('button',{name:'Inspect receipt'}).click();
  await confirm(page,'Apply recorded receipt');
  await expect(page.getByText('Applied',{exact:true})).toBeVisible();
  expect((await state(request)).recordedReceipt).toBe(true);
});
test('provider comparison and drill-down retain a qualified cohort and scope', async ({ page,request }) => {
  await signIn(page,admin+'providers',request,'admin');
  await expect(page.getByRole('table',{name:'Comparable model cohorts'})).toContainText('v2-test');
  await page.getByRole('row').filter({hasText:'v2-test'}).getByRole('button',{name:'Inspect my matching runs'}).click();
  await expect(page.getByRole('table',{name:'My comparable executions'})).toContainText('Build');
  expect((await state(request)).calls.some((item: {query?:{cohort?:string}}) => item.query?.cohort === MANIFEST)).toBe(true);
});
test('financial and weekly charts preserve units, exact values and partial coverage', async ({ page,request }) => {
  await signIn(page,engineer+'usage',request);
  await page.getByText('Known settled charges data and accessible chart alternative',{exact:true}).click();
  await expect(page.getByRole('table',{name:'Known settled charges (USD per UTC admission day)'})).toContainText('2.25');
  await page.getByText('Observed input tokens data and accessible chart alternative',{exact:true}).click();
  await expect(page.getByRole('table',{name:'Observed input tokens (tokens per UTC admission day)'})).toContainText('Unavailable');
  await page.getByRole('link',{name:'Quality & outcomes'}).click();
  await fixture(request,{mode:'partial'});
  await page.getByRole('button',{name:'View weekly reports'}).click();
  await page.getByText('Weekly tokens per accepted task data and accessible chart alternative',{exact:true}).click();
  await expect(page.getByRole('table',{name:'Weekly tokens per accepted task (tokens per accepted task)'})).toContainText('incomplete evidence');
});
test('small cohorts do not disclose derived counts', async ({ page,request }) => {
  await fixture(request,{mode:'suppressed'});
  await signIn(page,admin+'quality',request,'admin');
  await expect(page.getByText('Technical measures suppressed for this cohort.')).toBeVisible();
  await page.getByRole('button',{name:'View weekly reports'}).click();
  await page.getByText('Weekly adoption data and accessible chart alternative',{exact:true}).click();
  await expect(page.getByRole('table',{name:'Weekly adoption (active humans)'})).toContainText('Suppressed');
  await expect(page.getByRole('table',{name:'Weekly adoption (active humans)'})).not.toContainText('eligibleHumans');
  await expect(page.locator('main svg.chart')).toHaveCount(0);
});
test('@critical @responsive one sign-in changes modes and revalidates withdrawn Admin authority', async ({page,request}) => {
  await signIn(page,admin+'setup',request,'admin');
  await expect(page.getByRole('heading',{name:'System settings'})).toBeVisible();
  await page.getByRole('searchbox',{name:'Search configuration capabilities'}).fill('Retention');
  await expect(page.getByRole('table',{name:'Platform configuration availability'})).toContainText('Sampling');
  await expect(page.getByRole('table',{name:'Platform configuration availability'})).not.toContainText('Provider registration');
  await page.getByRole('link',{name:'User mode',exact:true}).click();
  await expect(page.getByRole('heading',{name:'Engineering overview'})).toBeVisible();
  await expect(page.getByRole('link',{name:'Members & access'})).toHaveCount(0);
  await expect(page.getByRole('link',{name:'Admin mode',exact:true})).toBeVisible();
  await fixture(request,{demoteAdmin:true});
  await page.getByRole('link',{name:'Admin mode',exact:true}).click();
  await expect(page.getByRole('heading',{name:'Workspace administration denied'})).toBeVisible();
  await expect(page.getByRole('link',{name:'Members & access'})).toHaveCount(0);
  expect((await state(request)).calls.filter((item: {verifiedPkce?:boolean}) => item.verifiedPkce)).toHaveLength(1);
});
test('headless machine credential scopes still separate observation and queue effects', async ({ request }) => {
  const reader = { Authorization:'Bearer ' + 'c'.repeat(64) };
  const submitter = { Authorization:'Bearer ' + 'd'.repeat(64) };
  const result = await request.get('/api/v1/observability/operations',{headers:reader});
  expect(result.status()).toBe(200);
  expect(await result.json()).toMatchObject({latest:{processCpuCores:.27},history:[{processCpuCores:.15},{processCpuCores:.27}],timings:[{p95Ms:4.25}]});
  const path = '/api/v1/tasks/00000000-0000-0000-0000-000000000099';
  expect((await request.put(path,{headers:reader})).status()).toBe(403);
  expect((await request.get(path,{headers:reader})).status()).toBe(404);
  expect((await request.put(path,{headers:submitter})).status()).toBe(202);
  expect(await (await request.get(path,{headers:reader})).json()).toMatchObject({state:'queued'});
});
test('revocation clears workspace contents even when the backend hides the denial as 404', async ({ page,request }) => {
  await signIn(page,engineer+'tasks',request);
  await expect(page.getByText('Restore scheduled build',{exact:true})).toBeVisible();
  await fixture(request,{revoked:true});
  await page.getByRole('button',{name:'Refresh',exact:true}).click();
  await expect(page.getByRole('heading',{name:'Workspace unavailable'})).toBeVisible();
  await expect(page.getByText('Restore scheduled build',{exact:true})).toHaveCount(0);
});
test('wrong OAuth state exchanges no token', async ({ page,request }) => {
  await fixture(request,{mode:'bad-state'});
  await signIn(page,engineer+'tasks',request);
  await expect(page.getByRole('alert')).toContainText('Sign-in failed');
  expect((await state(request)).calls.filter((item: {verifiedPkce?:boolean}) => item.verifiedPkce)).toHaveLength(0);
});
test('expired session clears project state', async ({ page,request }) => {
  await signIn(page,engineer+'tasks',request);
  await expect(page.getByText('Restore scheduled build',{exact:true})).toBeVisible();
  await fixture(request,{mode:'expired'});
  await page.getByRole('button',{name:'Refresh',exact:true}).click();
  await expect(page.getByRole('alert')).toContainText('Session expired');
  await expect(page.getByText('Restore scheduled build',{exact:true})).toHaveCount(0);
});
test('late results cannot restore a previous workspace after switch or sign-out', async ({ page,request }) => {
  await signIn(page,engineer+'overview',request);
  await expect(page.getByText('ENG-38 · Restore scheduled build',{exact:true})).toBeVisible();
  async function holdRefresh(workspace: string) {
    await page.getByRole('link',{name:'My work',exact:true}).click();
    await expect(page.getByRole('table',{name:'Assigned tasks'})).toBeVisible();
    let hold!: (route: Route) => void;
    const intercepted = new Promise<Route>(resolve => { hold = resolve; });
    await page.route('**/workspaces/'+workspace+'/backlog?*',hold,{times:1});
    await page.getByRole('button',{name:'Refresh',exact:true}).click();
    return intercepted;
  }
  async function releaseAndSettle(route: Route) {
    const request = route.request();
    try {
      await route.fulfill({json:[{id:T,issue:{title:'Stale source data'}}]});
    } catch (error) {
      if (!request.failure()) throw error;
    }
    const response = await request.response();
    if (response) await response.finished();
    else expect(request.failure()).not.toBeNull();
    // Let React process the settled query before inspecting the active identity's screen.
    await page.evaluate(() => new Promise<void>(done => requestAnimationFrame(() => requestAnimationFrame(() => done()))));
  }
  const firstRefresh = await holdRefresh(W);
  await page.getByRole('link',{name:'Switch workspace'}).click();
  await page.getByLabel('Workspace ID').fill(B);
  await page.getByRole('button',{name:'Open workspace'}).click();
  await expect(page.getByText('ENG-38 · Secondary workspace task')).toBeVisible();
  await releaseAndSettle(firstRefresh);
  await expect(page.getByText('ENG-38 · Secondary workspace task')).toBeVisible();
  await expect(page.getByText('Stale source data')).toHaveCount(0);

  const secondRefresh = await holdRefresh(B);
  await page.getByRole('button',{name:'Sign out'}).click();
  await releaseAndSettle(secondRefresh);
  await expect(page.getByRole('button',{name:'Sign in',exact:true})).toBeVisible();
  await expect(page.getByText('Stale source data')).toHaveCount(0);
});
for (const [mode,message] of [['oversized','Response exceeds'],['malformed','invalid JSON'],['limited','Service capacity reached']]) {
  test('bounded negative path for '+mode,async ({ page,request }) => {
    await fixture(request,{mode:mode!});
    await signIn(page,engineer+'tasks',request);
    await expect(page.getByRole('alert')).toContainText(message!);
    await expect(page.getByText('Restore scheduled build',{exact:true})).toHaveCount(0);
  });
}
test('@responsive @accessibility keyboard, responsive reflow, dialog focus and dark theme', async ({ page,request }) => {
  await signIn(page,engineer+'tasks/'+T,request);
  await expect(page.getByRole('heading',{name:'Restore scheduled build'})).toBeVisible();
  const trigger = page.getByRole('button',{name:'Start Analyze'});
  await trigger.focus();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('dialog')).toBeVisible();
  await expect(page.getByRole('dialog').getByRole('button',{name:'Cancel'})).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(trigger).toBeFocused();
  await page.getByRole('button',{name:'Dark theme'}).click();
  await a11y(page);
  for (const width of [390,768,1440]) {
    await page.setViewportSize({width,height:900});
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  }
});
for (const area of ['admin','user']) {
  test('@visual @accessibility '+area+' landing',async ({ page,request },info) => {
    await page.clock.setFixedTime(new Date('2026-12-08T08:00:00Z'));
    await signIn(page,(area === 'admin' ? admin : engineer)+'overview',request,area === 'admin' ? 'admin' : 'engineer');
    await expect(page.getByRole('heading',{level:1,name:/overview/})).toBeVisible();
    await expect(page.getByText('Loading…',{exact:true})).toHaveCount(0);
    await a11y(page);
    await page.screenshot({path:info.outputPath(area+'-landing.png'),animations:'disabled'});
    await expect(page).toHaveScreenshot(area+'-landing.png',{ animations:'disabled',maxDiffPixelRatio:0.002 });
  });
}
test('assigned task pages remain bounded during repeated navigation',async ({ page,request }) => {
  await fixture(request,{mode:'large'});
  await signIn(page,engineer+'tasks',request);
  await expect(page.getByRole('table',{name:'Assigned tasks'}).getByRole('row')).toHaveCount(51);
  await page.getByRole('button',{name:'Next page'}).click();
  await expect(page.getByRole('table',{name:'Assigned tasks'}).getByRole('row')).toHaveCount(21);
  await page.getByRole('button',{name:'Previous page'}).click();
  await expect(page.getByRole('table',{name:'Assigned tasks'}).getByRole('row')).toHaveCount(51);
  for (let iteration = 0; iteration < 3; iteration++) {
    await page.getByRole('link',{name:'Runs',exact:true}).click();
    await expect(page.getByRole('table',{name:'Run history'})).toContainText('Build');
    await page.getByRole('link',{name:'My work',exact:true}).click();
    await expect(page.getByRole('table',{name:'Assigned tasks'})).toContainText('Restore scheduled build');
  }
  const apiCalls = (await state(request)).calls.length;
  expect(apiCalls).toBeLessThan(45);
});

test('workspace allowance and versioned incident policy changes can be re-read', async ({page,request}) => {
  await signIn(page,admin+'finance',request,'admin');
  await page.getByLabel('Limit in USD').fill('9.25');
  await page.getByLabel('Opening consumption in USD').fill('1.25');
  await confirm(page,'Register funding allowance');
  await expect(page.getByText('Workspace funding allowance recorded.')).toBeVisible();
  expect((await state(request)).funding).toEqual([{funding:'MeteredMonetary', limitUsd:'9.25',openingConsumedUsd:'1.25'}]);
  await page.getByRole('link',{name:'Policies & audit'}).click();
  await page.getByRole('button',{name:/Inspect rule/}).click();
  await page.getByLabel('Threshold in metric units').fill('42');
  await page.getByRole('button',{name:'Review rule version'}).click();
  await confirm(page,'Record policy version');
  await expect(page.getByRole('table',{name:'Current operational policies'})).toContainText('42');
  expect((await state(request)).policy).toMatchObject({version:2,threshold:42,metric:'QueueAgeSeconds'});
});
test('stale credit submission leaves credit balance unchanged',async ({page,request}) => {
  await fixture(request,{mode:'credit-conflict'});
  await signIn(page,admin+'members',request,'admin');
  await page.getByRole('row').filter({hasText:USER}).getByRole('button',{name:/Manage member/}).click();
  await page.getByLabel('Amount in USD').fill('2');
  await page.getByLabel('Reason',{exact:true}).fill('Conflicting revision fixture');
  await confirm(page,'Apply versioned credit change');
  await expect(page.getByRole('alert')).toContainText('Stale revision');
  await expect(page.getByRole('button',{name:'Apply versioned credit change'})).toBeDisabled();
  expect(await state(request)).toMatchObject({credit:5,creditVersion:2});
});
test('a workspace role change and direct API refusal do not confer cross-workspace admin',async ({page,request}) => {
  await signIn(page,admin+'overview',request,'admin');
  await expect(page.getByRole('heading',{name:'Workspace overview'})).toBeVisible();
  await page.getByRole('link',{name:'Switch workspace'}).click();
  await page.getByLabel('Workspace ID').fill(B);
  await page.getByRole('button',{name:'Open workspace'}).click();
  await expect(page.getByRole('heading',{name:'Workspace administration denied'})).toBeVisible();
  const path = '/api/v1/workspaces/'+B+'/members/'+USER+'/role?role=Administrator&revision=1';
  expect((await request.put(path,{headers:{Authorization:'Bearer fixture-admin-token'}})).status()).toBe(404);
  expect((await state(request)).members[USER]).toMatchObject({role:0,revision:1});
});
test('service interruption shows unavailable values and refresh recovers', async ({page,request}) => {
  await fixture(request,{mode:'outage'});
  await signIn(page,engineer+'tasks',request);
  await expect(page.getByRole('alert')).toContainText('service or outcome is unavailable');
  await expect(page.getByText('Restore scheduled build',{exact:true})).toHaveCount(0);
  await fixture(request,{mode:'normal'});
  await page.getByRole('button',{name:'Refresh',exact:true}).click();
  await expect(page.getByText('Restore scheduled build',{exact:true})).toBeVisible();
});
test('untrusted response redirect is refused without restoring stale content',async ({page,request}) => {
  await fixture(request,{mode:'redirect'});
  const backlog = '/api/v1/workspaces/'+W+'/backlog';
  expectedRefusals.get(page)?.add(backlog);
  blockedRedirectConsole.set(page,{path:'/__fixture/state',observed:false});
  const refused = page.waitForEvent('requestfailed',event => new URL(event.url()).pathname === backlog);
  const requested: string[] = [];
  page.on('request',event => requested.push(new URL(event.url()).pathname));
  await signIn(page,engineer+'tasks',request);
  await refused;
  await expect(page.getByRole('alert')).toContainText('request could not be completed');
  expect(requested).not.toContain('/__fixture/state');
  await expect(page.getByText('Restore scheduled build',{exact:true})).toHaveCount(0);
});

const visualPages = [
  {name:'admin-system-settings', page:'setup', area:'workspace', heading:'System settings'},
  {name:'admin-comparisons', page:'providers', area:'workspace', heading:'Provider and model comparisons'},
  {name:'admin-recovery', page:'recovery', area:'workspace', heading:'Workspace recovery'},
  {name:'user-usage', page:'usage', area:'engineer', heading:'Usage and credits'},
  {name:'user-quality', page:'quality', area:'engineer', heading:'Quality and outcomes'},
  {name:'workspace-members', page:'members', area:'workspace', heading:'Members and access'},
  {name:'workspace-finance', page:'finance', area:'workspace', heading:'Budgets and usage'},
  {name:'workspace-policy', page:'governance', area:'workspace', heading:'Policies and audit'},
  {name:'workspace-incidents', page:'incidents', area:'workspace', heading:'Workspace incidents'},
  {name:'workspace-sources', page:'sources', area:'workspace', heading:'Work sources'},
  {name:'workspace-quality', page:'quality', area:'workspace', heading:'Engineering quality and adoption'},
  {name:'engineer-task', page:'tasks/'+T, area:'engineer', heading:'Restore scheduled build'},
  {name:'engineer-run', page:'runs/'+T+'/'+RUN, area:'engineer', heading:'Build run'},
  {name:'engineer-clarification', page:'clarifications', area:'engineer', heading:'Clarifications'},
];
for (const item of visualPages) {
  test('@visual @accessibility '+item.name,async ({page,request}) => {
    await page.clock.setFixedTime(new Date('2026-12-08T08:00:00Z'));
    await signIn(page,(item.area === 'workspace' ? admin : engineer)+item.page,request,item.area === 'workspace' ? 'admin' : 'engineer');
    await expect(page.getByRole('heading',{level:1,name:item.heading,exact:true})).toBeVisible();
    await expect(page.getByText('Loading…',{exact:true})).toHaveCount(0);
    await a11y(page);
    await expect(page).toHaveScreenshot(item.name+'.png',{animations:'disabled',maxDiffPixelRatio:0.002});
  });
}
test('@visual @accessibility confirmation in dark mobile layout',async ({page,request}) => {
  await page.clock.setFixedTime(new Date('2026-12-08T08:00:00Z'));
  await page.setViewportSize({width:390,height:844});
  await signIn(page,engineer+'tasks/'+T,request);
  await page.getByRole('button',{name:'Dark theme'}).click();
  await page.getByRole('button',{name:'Start Analyze'}).click();
  await expect(page.getByRole('dialog',{name:'Start Analyze'})).toBeVisible();
  await a11y(page);
  await expect(page).toHaveScreenshot('engineer-confirm-dark-mobile.png',{animations:'disabled',maxDiffPixelRatio:0.002});
});
test('@visual @accessibility permissions and outage states remain accessible',async ({page,request}) => {
  await page.clock.setFixedTime(new Date('2026-12-08T08:00:00Z'));
  await signIn(page,admin+'members',request);
  await expect(page.getByRole('heading',{name:'Workspace administration denied'})).toBeVisible();
  await a11y(page);
  await expect(page).toHaveScreenshot('workspace-permission-denied.png',{animations:'disabled',maxDiffPixelRatio:0.002});
  await fixture(request,{mode:'outage'});
  await signIn(page,engineer+'tasks',request);
  await expect(page.getByRole('alert')).toContainText('service or outcome is unavailable');
  await a11y(page);
  await expect(page).toHaveScreenshot('user-outage.png',{animations:'disabled',maxDiffPixelRatio:0.002});
});
test('@visual @accessibility Admin financial controls in dark mobile layout',async ({page,request}) => {
  await page.clock.setFixedTime(new Date('2026-12-08T08:00:00Z'));
  await page.setViewportSize({width:390,height:844});
  await signIn(page,admin+'finance',request,'admin');
  await page.getByRole('button',{name:'Dark theme'}).click();
  await expect(page.getByRole('heading',{name:'Budgets and usage'})).toBeVisible();
  await expect(page.getByText('Loading…',{exact:true})).toHaveCount(0);
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  await a11y(page);
  await expect(page).toHaveScreenshot('admin-finance-dark-mobile.png',{animations:'disabled',maxDiffPixelRatio:0.002});
});

test('continuing and cancelling a run update the exact current execution', async ({page,request}) => {
  await signIn(page,engineer+'runs/'+T+'/'+RUN,request);
  await confirm(page,'Continue run');
  await expect(page.getByRole('region',{name:'Current execution',exact:true})).toContainText('Queued');
  await confirm(page,'Cancel run');
  await expect(page.getByRole('region',{name:'Current execution',exact:true})).toContainText('Cancelled');
  await expect(page.getByRole('button',{name:'Continue run'})).toBeDisabled();
  expect((await state(request)).runTransitions[RUN]).toBe('Cancelled');
});
test('workspace UTC filters and team assignment preserve exact source revision', async ({page,request}) => {
  await signIn(page,admin+'overview',request,'admin');
  await page.getByLabel('From (UTC)').fill('2026-12-01');
  await page.getByLabel('Until, exclusive (UTC)').fill('2026-12-08');
  await page.getByRole('button',{name:'Apply range'}).click();
  await expect(page.getByText('2026-12-01T00:00:00Z to 2026-12-08T00:00:00Z',{exact:false})).toBeVisible();
  await page.getByRole('link',{name:'Team backlog',exact:true}).first().click();
  await page.getByRole('searchbox').fill('scheduled');
  await page.getByRole('link',{name:'Open ENG-38'}).click();
  await page.getByRole('combobox',{name:'Owner',exact:true}).selectOption(USER);
  await page.getByRole('combobox',{name:'Delegate',exact:true}).selectOption(ADMIN);
  await confirm(page,'Apply assignment');
  await expect(page.getByText('Assignment recorded.')).toBeVisible();
  expect((await state(request)).assignment).toEqual({owner:USER,delegate:ADMIN});
  expect((await state(request)).calls.some((record: {path:string; query?:{revision:string}}) =>
    record.path.endsWith('/assignment') && record.query?.revision === 'fixture-source-17')).toBe(true);
});
test('workspace administrator can disable and reinvite, and only the invitee can accept', async ({page,request}) => {
  await signIn(page,admin+'members',request,'admin');
  await page.getByRole('row').filter({hasText:USER}).getByRole('button',{name:/Manage member/}).click();
  await confirm(page,'Disable membership');
  await expect(page.getByRole('row').filter({hasText:USER})).toContainText('Disabled');
  await confirm(page,'Reinvite member');
  await expect(page.getByRole('row').filter({hasText:USER})).toContainText('Invited');
  expect((await state(request)).members[USER]).toMatchObject({status:0,revision:3});
  await signIn(page,engineer+'overview',request);
  await expect(page.getByRole('heading',{name:'Workspace invitation'})).toBeVisible();
  await page.getByRole('button',{name:'Accept invitation'}).click();
  await expect(page.getByRole('heading',{name:'Engineering overview'})).toBeVisible();
  expect((await state(request)).members[USER]).toMatchObject({status:1,revision:4});
});
test('member usage stays anchored to the selected principal and UTC interval', async ({page,request}) => {
  await signIn(page,admin+'members',request,'admin');
  await page.getByRole('row').filter({hasText:USER}).getByRole('button',{name:/Manage member/}).click();
  const activity=page.getByRole('region',{name:'Member usage',exact:true});
  await activity.getByLabel('From (UTC)').fill('2026-12-01');
  await activity.getByLabel('Until, exclusive (UTC)').fill('2026-12-08');
  await activity.getByRole('button',{name:'Apply range'}).click();
  await expect(activity).toContainText('2026-12-01T00:00:00Z');
  await expect(activity.getByRole('region',{name:'Task outcomes by execution mode'})
    .getByRole('cell',{name:'Analyze',exact:true})).toBeVisible();
  const expectedPath='/api/v1/workspaces/'+W+'/members/'+USER+'/activity';
  expect((await state(request)).calls.some((record: {path:string;query?:{fromUtc:string}}) =>
    record.path === expectedPath && record.query?.fromUtc === '2026-12-01T00:00:00Z')).toBe(true);
});

test('@visual @accessibility individual installation enters User from the same Admin sign-in', async ({ page,request }) => {
  await page.clock.setFixedTime(new Date('2026-12-08T08:00:00Z'));
  await fixture(request,{individual:true});
  await signIn(page,admin+'setup',request,'admin');
  await expect(page.getByRole('heading',{name:'Set up a personal installation'})).toBeVisible();
  await a11y(page);
  await expect(page).toHaveScreenshot('individual-admin-light-desktop.png',{animations:'disabled',maxDiffPixelRatio:0.002});
  await page.getByRole('link',{name:'User mode',exact:true}).click();
  await expect(page.getByRole('heading',{name:'Engineering overview'})).toBeVisible();
  await expect(page.getByText('Loading…',{exact:true})).toHaveCount(0);
  await a11y(page);
  await expect(page).toHaveScreenshot('individual-user-light-desktop.png',{animations:'disabled',maxDiffPixelRatio:0.002});
  expect(Object.keys((await state(request)).members)).toHaveLength(1);
  expect((await state(request)).calls.filter((item: {verifiedPkce?:boolean}) => item.verifiedPkce)).toHaveLength(1);
});

test('@critical an unsubmitted Admin funding change is discarded when switching modes', async ({ page, request }) => {
  await signIn(page, admin + 'finance', request, 'admin');
  const allowance = page.getByRole('region', { name:'Register a workspace funding allowance', exact:true });
  await allowance.getByLabel('Limit in USD').fill('19.25');
  await expect(allowance.getByRole('button', { name:'Register funding allowance' })).toBeEnabled();
  await page.getByRole('link', { name:'User mode', exact:true }).click();
  await expect(page.getByRole('heading', { name:'Engineering overview' })).toBeVisible();
  await expect(allowance).toHaveCount(0);
  await page.getByRole('link', { name:'Admin mode', exact:true }).click();
  await page.getByRole('link', { name:'Budgets & usage', exact:true }).click();
  await expect(allowance.getByLabel('Limit in USD')).toHaveValue('');
  await expect(allowance.getByRole('button', { name:'Register funding allowance' })).toBeDisabled();
  expect((await state(request)).funding).toEqual([]);
});

test('@critical @responsive installation read authority opens independent of workspace and disappears on withdrawal', async ({page,request}) => {
  await fixture(request,{installationGrant:true,revoked:true});
  await signIn(page,'/console/admin',request,'admin');
  const infrastructure=page.getByRole('region',{name:'Installation infrastructure'});
  await expect(infrastructure).toContainText('declarative-checks');
  await expect(infrastructure).toContainText('Maintenance readiness is unverified.');
  const governance = page.getByRole('table',{name:'Retained installation decisions'});
  await expect(governance).toContainText('DeploymentControls');
  const rules=page.getByRole('table',{name:'Foundational safeguards and consequences'});
  await expect(rules.getByRole('row')).toHaveCount(9);
  await expect(rules).toContainText('publication-authorization');
  const accounts = page.getByRole('table',{name:'Global capacity accounts'});
  await expect(accounts).toContainText('987654321098765432.125');
  await expect(accounts).toContainText('EUR');
  const registered = page.getByRole('table',{name:'Registered providers'});
  await expect(registered).toContainText('synthetic-registration');
  const configuration = page.getByRole('region',{name:'Installation startup configuration'});
  await expect(configuration).toContainText('fixture-offline');
  const preview = page.getByRole('form',{name:'Preview startup configuration'});
  await preview.getByLabel('Dispatch').check();
  await preview.getByRole('button',{name:'Preview changes'}).click();
  await expect(preview).toContainText('Changes requiring restart');
  await expect(preview).toContainText('d'.repeat(64));
  await expect(page.getByRole('region',{name:'Installation health'})).toContainText('Healthy');
  await expect(page.getByRole('region',{name:'Your workspaces'}).getByRole('button',{name:W,exact:true})).toHaveCount(0);
  await expect(page.getByRole('link',{name:'Members & access'})).toHaveCount(0);
  await a11y(page);
  await fixture(request,{installationGrant:false});
  await page.evaluate(() => window.dispatchEvent(new Event('focus')));
  await expect(configuration).toHaveCount(0);
  await expect(registered).toHaveCount(0);
  await expect(accounts).toHaveCount(0);
  await expect(governance).toHaveCount(0);
  await expect(infrastructure).toHaveCount(0);
  await expect(rules).toHaveCount(0);
  await expect(page.getByRole('region',{name:'Installation health'})).toHaveCount(0);
  await expect(page.getByRole('button',{name:'Open workspace'})).toBeVisible();
});

test('@critical @responsive managed settings require distinct stage, activation and rollback decisions', async ({page,request}) => {
  await fixture(request,{installationGrant:true,managedLifecycle:true});
  await signIn(page,'/console/admin',request,'admin');
  await page.getByRole('button',{name:'View configuration lifecycle'}).click();
  await page.getByLabel('Allow admission').uncheck();
  await confirm(page,'Stage settings');
  await expect(page.getByRole('button',{name:'Activate staged settings'})).toBeVisible();
  await expect(page.getByText('Selected settings await a Worker restart.')).toHaveCount(0);
  await confirm(page,'Activate staged settings');
  await expect(page.getByText('Selected settings await a Worker restart.')).toBeVisible();
  await page.getByLabel('Prior activation version').fill('0');
  await confirm(page,'Select rollback version');
  await expect(page.getByText('rollback',{exact:true})).toBeVisible();
  await a11y(page);
  await fixture(request,{installationGrant:false});
  await page.evaluate(() => window.dispatchEvent(new Event('focus')));
  await expect(page.getByRole('heading',{name:'Configuration lifecycle'})).toHaveCount(0);
});

test('@critical @responsive engineering selections retain their deployment revision until activation and restart',async({page,request})=>{
  await fixture(request,{installationGrant:true,engineeringGenerations:true});
  await signIn(page,'/console/admin',request,'admin');
  const panel=page.getByRole('region',{name:'Engineering generations'});
  await panel.getByLabel('Approved engineering generation').selectOption({index:2});
  await expect(panel.getByRole('table',{name:'Generation providers'})).toContainText('fixture-local');
  await confirm(page,'Stage engineering generation');await confirm(page,'Activate engineering generation');
  await expect(panel).toContainText('Selected engineering generation awaits Worker restart.');
  await panel.getByLabel('Engineering rollback version').selectOption('0');await confirm(page,'Roll back engineering generation');
  await expect(panel.getByText('rollback',{exact:true})).toBeVisible();await a11y(page);
});

test('@critical @responsive global USD ceilings respect account bounds and a separately confirmed operation',async({page,request})=>{
  await fixture(request,{installationGrant:true,financeManaged:true});
  await signIn(page,'/console/admin',request,'admin');
  const panel=page.getByRole('region',{name:'Global financial accounts'});
  await panel.getByLabel('New USD ceiling').fill('101');
  await expect(panel.getByRole('button',{name:'Change financial ceiling'})).toBeDisabled();
  await panel.getByLabel('New USD ceiling').fill('80.123456');await confirm(page,'Change financial ceiling');
  await expect(panel.getByRole('table').getByText('80.123456')).toBeVisible();
  await expect(panel.getByRole('table').getByText('100',{exact:true})).toBeVisible();
  await a11y(page);
  await fixture(request,{installationGrant:false});
  await page.evaluate(()=>window.dispatchEvent(new Event('focus')));
  await expect(panel).toHaveCount(0);
});

test('@critical @responsive personal governance shows only the selected assigned run',async ({page,request}) => {
  await signIn(page,engineer+'runs/'+T+'/'+RUN,request);
  await page.getByRole('button',{name:'Governance evidence',exact:true}).click();
  const decisions=page.getByRole('table',{name:'Personal decisions for this run'});
  await expect(decisions).toContainText('DispatchAuthority');
  await expect(decisions).toContainText('Unconfirmed');
  await expect(page.getByRole('button',{name:'Next decisions'})).toBeDisabled();
  await page.getByRole('button',{name:'Provider evidence',exact:true}).click();
  const providers=page.getByRole('table',{name:'Personal provider evidence'});
  await expect(providers).toContainText('fixture-worker');
  await expect(providers).toContainText('Succeeded');
  await expect(providers.getByRole('cell',{name:'Unknown',exact:true})).toHaveCount(2);
  await a11y(page);
});

test('@critical @responsive administrator changes an enrolled workspace display name',async({page,request})=>{
  await fixture(request,{manageNames:true});
  await signIn(page,admin+'overview',request,'admin');
  await page.getByRole('button',{name:'View workspace settings'}).click();
  await page.getByLabel('New workspace display name').fill('Integration team');
  await confirm(page,'Save workspace name');
  await expect(page.getByRole('region',{name:'Workspace settings'}).getByText('Integration team',{exact:true})).toBeVisible();
  await expect(page.getByRole('button',{name:'Save workspace name'})).toBeDisabled();
  await a11y(page);
});

test('@critical @responsive enrolled provider metadata requires an explicit catalog request',async({page,request})=>{
  await fixture(request,{installationGrant:true,discoverModels:true});
  await signIn(page,'/console/admin',request,'admin');
  const button=page.getByRole('button',{name:'Discover models for synthetic-registration'});
  await expect(button).toBeVisible();
  const table=page.getByRole('table',{name:'Discovered models for synthetic-registration'});
  await expect(table).toHaveCount(0);await button.click();await expect(table).toContainText('fixture-v1');
  await a11y(page);
});

test('@critical @responsive personal recovery shows attributed dispatches without mutation controls',async({page,request})=>{
  await signIn(page,engineer+'runs/'+T+'/'+RUN,request);
  await page.getByRole('button',{name:'Unresolved dispatches',exact:true}).click();
  const cases=page.getByRole('table',{name:'Personal dispatches requiring reconciliation'});
  await expect(cases).toContainText('UncertainDispatch');await expect(cases).toContainText(RUN);
  await expect(cases.getByRole('button')).toHaveCount(2);
  await expect(cases.getByRole('button',{name:'Copy '+RUN,exact:true})).toHaveCount(1);
  await expect(cases.getByRole('button',{name:'Copy '+DISPATCH,exact:true})).toHaveCount(1);
  await a11y(page);
});

test('@critical @responsive public credential selection separates route qualification from unknown credential validity',async({page,request})=>{
  await fixture(request,{installationGrant:true,credentialReferences:true});
  await signIn(page,'/console/admin',request,'admin');
  await page.getByLabel('Enrolled provider').selectOption({label:'fixture-custody'});
  await expect(page.getByText(/Upstream credential validity, qualification and expiry are unknown/)).toBeVisible();
  await page.getByRole('button',{name:'Validate selected credential metadata'}).click();
  await expect(page.getByText('Selected public version and receipt verified.')).toBeVisible();
  await a11y(page);
});

test('@critical @responsive billing reconciliation preserves uncertain exposure for an exact workspace receipt',async({page,request})=>{
  await fixture(request,{installationGrant:true,billingReconcile:true});
  await signIn(page,admin+'recovery',request,'admin');
  await page.getByRole('button',{name:'Inspect receipt'}).click();
  await confirm(page,'Reconcile recorded billing receipt');
  await expect(page.getByText(/uncertain exposure remains held/)).toBeVisible();await a11y(page);
});

test('@critical @responsive installation runtime history preserves measurement scopes, units and gaps',async({page,request})=>{
  await fixture(request,{installationGrant:true,runtimeHistory:true});
  await signIn(page,'/console/admin',request,'admin');
  const panel=page.getByRole('region',{name:'Installation runtime history'});
  await expect(panel.getByText('2 retained samples. Sampling interval 5 seconds.')).toBeVisible();
  await panel.getByText('Process CPU usage data and accessible chart alternative').click();
  const table=panel.getByRole('table',{name:'Process CPU usage (cores)'});
  await expect(table).toContainText('Unavailable');await expect(table).toContainText('0.125');
  const durations=panel.getByRole('table',{name:'Retained operation durations in milliseconds'});
  await expect(durations).toContainText('4.25');await expect(durations).toContainText('Retained completed spans');
  await panel.getByLabel('Runtime measure').selectOption('queued');
  await expect(panel.getByRole('table',{name:'Queued jobs (jobs)'})).toContainText('0');
  await a11y(page);
});


test('@critical @responsive delegated workspace eligibility requires exact admin authority and survives refresh',async({page,request})=>{
  await fixture(request,{delegateProviders:true});await signIn(page,admin+'overview',request,'admin');
  const panel=page.getByRole('region',{name:'Delegated provider eligibility',exact:true});
  await panel.getByRole('button',{name:'View provider policy'}).click();
  await expect(panel).toContainText('inherits the eligible installation providers');
  await panel.getByLabel('synthetic-registration').uncheck();await confirm(page,'Save provider restriction');
  await expect(panel).toContainText('Effective providers: No providers. Policy revision 1.');
  await panel.getByRole('button',{name:'Refresh provider policy'}).click();
  await expect(panel.getByLabel('synthetic-registration')).not.toBeChecked();await a11y(page);
  await fixture(request,{delegateProviders:false});await panel.getByRole('button',{name:'Refresh provider policy'}).click();
  await expect(panel.getByRole('checkbox')).toHaveCount(0);
});
