import { readFileSync, renameSync } from 'node:fs';
import { spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { chromium } from 'playwright';
import { expect } from '@playwright/test';
import assert from 'node:assert/strict';

if (process.env.CONFLUXOR_V061_OWNER_NATIVE !== '1') {
  console.error('Run the baseline browser journey through verify-owner-native.sh in a normal terminal.');
  process.exit(2);
}

const { origin, workspace, task, outsider, journey, spki, recovery, directoryMaterial, generationMaterial, fundingMaterial, integrated } = JSON.parse(readFileSync(0, 'utf8'));
const root = '/api/v1/workspaces/' + workspace;
let step = 'Chromium launch';
let browser;

const button = (page, name) => page.getByRole('button', { name, exact:true });
const link = (page, name) => page.getByRole('link', { name, exact:true });
const heading = (page, name) => page.getByRole('heading', { name, exact:true });
const matchingResponse = async (page, method, path, action) => {
  const wait = page.waitForResponse(response => {
    const url = new URL(response.url());
    return url.origin === origin && url.pathname === path && response.request().method() === method;
  });
  const [response] = await Promise.all([wait, action()]);
  return response;
};
const assertStatus = async (page, method, path, expected, action) => {
  const response = await matchingResponse(page, method, path, action);
  assert.equal(response.status(), expected);
  return response;
};

async function signIn(subject, mode, path, observePage) {
  const context = await browser.newContext();
  await context.addCookies([{ url:origin, name:'v061-fixture-user', value:subject, secure:true, httpOnly:true, sameSite:'Strict' }]);
  const page = await context.newPage();
  const errors = [];
  page.on('pageerror', error => errors.push(error.name));
  observePage?.(page);
  await page.goto(origin + '/console/' + mode + (path === undefined ? '' : '/' + workspace + '/' + path));
  await button(page, 'Sign in').click();
  await button(page, 'Sign in').waitFor({ state:'detached' });
  return { context, page, errors };
}

async function confirm(page, name) {
  await button(page, name).click();
  await button(page.getByRole('dialog', { name, exact:true }), 'Confirm').click();
}

async function workflow() {
  step = 'one authorized owner enters both modes';
  const { page, errors } = await signIn('owner', 'admin', 'setup');
  await heading(page, 'System settings').waitFor();
  await link(page, 'User mode').click();
  await heading(page, 'Engineering overview').waitFor();
  await expect(link(page, 'Members & access')).toHaveCount(0);
  await link(page, 'Admin mode').click();
  await heading(page, 'Workspace overview').waitFor();
  await link(page, 'User mode').click();
  await link(page, 'My work').click();
  await page.locator('a[href$="/tasks/' + task + '"]').click();
  const runs = {};
  let digest;
  let governance;
  let history;
  let providerEvidence;
  const modes = journey === 'publication' ? [['Build','reproduction']] :
    [['Analyze','regression'], ['Assist','diagnosis'], ['Build','reproduction']];
  for (const [mode, answer] of modes) {
    step = mode + ' admission and clarification';
    await page.getByLabel('Execution mode').selectOption(mode);
    await confirm(page, 'Start ' + mode);
    await heading(page, mode + ' run').waitFor();
    const run = new URL(page.url()).pathname.split('/').at(-1);
    await link(page, 'Open clarifications').click();
    await page.getByRole('row').filter({ hasText:run }).getByRole('button', { name:'Review questions', exact:true }).click();
    const form = page.getByRole('region', { name:'Answer scoped clarification', exact:true });
    const fields = await form.getByRole('textbox').all();
    assert.ok(fields.length > 0);
    for (const field of fields) await field.fill(answer);
    await assertStatus(page, 'POST', '/api/v1/runs/' + run + '/clarification/answer', 204,
      () => button(form, 'Submit scoped answers').press('Enter'));
    await form.getByText('Clarification response recorded.', { exact:false }).waitFor();
    await link(form, 'Open run').click();
    const execution = page.getByRole('region', { name:'Current execution', exact:true });
    const path = root + '/backlog/' + task + '/runs/' + run;
    step = mode + ' terminal status';
    await expect.poll(async () => {
      step = mode + ' refresh current execution status';
      const response = await matchingResponse(page, 'GET', path, () => button(execution, 'Refresh status').click());
      // A concurrent run update can withhold an outdated snapshot at the response handoff.
      if (response.status() === 409) {
        step = mode + ' read withheld run detail body from the browser';
        const body = await response.body().catch(error => {
          step += /Network\.getResponseBody/.test(error.message) ? ' (browser protocol error)' : ' (response read error)';
          throw error;
        });
        step = mode + ' verify zero bytes on conflicted run detail';
        assert.equal(body.length, 0, 'Conflicted run detail must withhold its body');
        step = mode + ' recover after a withheld run detail';
        return undefined;
      }
      step = mode + ' decode current execution status';
      assert.equal(response.status(), 200);
      const state = (await response.json()).state;
      step = mode + ' reach completed execution';
      return state;
    }, { timeout:30_000 }).toBe('Completed');
    if (mode === 'Analyze' && integrated) {
      step = 'show paged history for the completed Analyze run';
      await button(page,'Run history').click();
      const pageRead=page.waitForResponse(response=>response.url()===origin+path+'/history?afterVersion=0&limit=50');
      await button(page,'Read history in pages').click();
      const checkpoints=await pageRead;
      assert.equal(checkpoints.status(),200);
      history=await checkpoints.json();
      assert.ok(history.some(row=>row.kind==='Answered') && history.some(row=>row.kind==='Dispatched'));
      await expect(page.getByRole('region',{name:'Run history'}).locator('details')).toHaveCount(history.length);
      step = 'verify provider evidence for the completed Analyze run';
      const providerReply=await assertStatus(page,'GET',root+'/self/provider-evidence',200,()=>button(page,'Provider evidence').click());
      providerEvidence=await providerReply.json();
      assert.equal(providerEvidence.run,run);
      assert.ok(providerEvidence.rows.length>0 && providerEvidence.rows.length<=65);
      const table=page.getByRole('table',{name:'Personal provider evidence'});
      for(const row of providerEvidence.rows){
        const visible=table.getByRole('row').filter({hasText:row.dispatch});
        await expect(visible).toContainText(row.job);
        for(const value of [row.provider,row.model,row.modelRevision,row.providerOutcome])await expect(visible).toContainText(value??'Unknown');
      }
      step = 'verify governance evidence for the completed Analyze run';
      const reply = await assertStatus(page,'GET',root+'/self/governance',200,() => button(page,'Governance evidence').click());
      governance = await reply.json();
      assert.equal(governance.workspace,workspace);
      assert.equal(governance.task,task);
      assert.equal(governance.run,run);
      assert.ok(governance.rows.some(row => row.outcome === 'Allowed'));
      await page.getByRole('table',{name:'Personal decisions for this run'}).waitFor();
    }
    if (mode !== 'Build') {
      await assertStatus(page, 'GET', path + '/output', 200, () => button(page, 'Engineering output').click());
      await page.getByRole('region', { name:'Engineering output', exact:true }).getByRole('term').first().waitFor();
      await link(page, 'Open source task').click();
    } else {
      step = 'open the candidate and publication panel';
      await button(page, 'Candidate & publication').click();
      step = 'load the exact candidate manifest';
      const manifest = await assertStatus(page, 'GET', path + '/candidate/publication', 200,
        () => button(page, 'Load candidate and manifest').click());
      digest = (await manifest.json()).digest;
      assert.match(digest, /^[a-f0-9]{64}$/i);
      step = 'show the exact changed file and require explicit review';
      await page.getByText('src/settings.json', { exact:true }).waitFor();
      await expect(button(page, 'Approve exact manifest')).toBeDisabled();
      await expect(button(page, 'Publish approved draft')).toBeDisabled();
      await page.getByRole('checkbox', { name:/I reviewed this exact manifest/ }).check();
      step = 'approve the exact manifest';
      const effect = path + '/candidate/publication/' + digest;
      await assertStatus(page, 'POST', effect + '/approve', 202, () => button(page, 'Approve exact manifest').click());
      await page.getByText('Exact manifest approved.', { exact:false }).waitFor();
      const publishPath = effect + '/publish';
      step = 'open the separate publication confirmation';
      await button(page, 'Publish approved draft').click();
      const dialog = page.getByRole('dialog', { name:'Publish approved draft', exact:true });
      const markPublishRequest = request => {
        const url = new URL(request.url());
        if (url.origin === origin && url.pathname === publishPath && request.method() === 'POST')
          step = 'receive the separate publication refusal from the Worker';
      };
      page.on('request', markPublishRequest);
      try {
        step = 'confirm publication and pass the exact manifest recheck';
        await assertStatus(page, 'POST', publishPath, 503, () => button(dialog, 'Confirm').click());
      } finally {
        page.off('request', markPublishRequest);
      }
      step = 'show that publication may be unresolved after Worker refusal';
      await page.getByText('Publication may be unresolved.', { exact:false }).waitFor();
      step = 'reconcile the exact publication receipt';
      const reconciliation = page.waitForResponse(response => new URL(response.url()).pathname === effect + '/reconcile');
      await button(page, 'Check for existing draft').press('Enter');
      const result = await reconciliation;
      if (journey === 'publication') {
        assert.equal(result.status(), 200);
        assert.equal((await result.json()).state, 'Published');
      } else {
        assert.ok([409, 503].includes(result.status()), 'Reconciliation must refuse without confirmed evidence');
      }
    }
    runs[mode] = run;
  }
  if (journey === 'workflow') {
    step = 'reviewed outcome for an exact completed run';
    await link(page, 'Open source task').click();
    const outcome = page.getByRole('region', { name:'Reviewed outcome', exact:true });
    await button(outcome, 'Load outcome history').click();
    await outcome.getByLabel('Reviewed run').selectOption(runs.Analyze);
    await outcome.getByLabel('Disposition').selectOption('Accepted');
    await outcome.getByRole('checkbox', { name:/I reviewed this exact run/ }).check();
    await assertStatus(page, 'POST', root + '/reports/tasks/' + task + '/outcomes', 200,
      () => button(outcome, 'Record reviewed outcome').click());
  }
  step = 'personal financial and reviewed outcome evidence';
  await assertStatus(page, 'GET', root + '/observability/self-financial', 200, () => link(page, 'Usage & credits').click());
  await heading(page, 'Usage and credits').waitFor();
  await expect(page.getByText('Known settlement', { exact:true })).toBeVisible();
  await link(page, 'Quality & outcomes').click();
  await heading(page, 'Quality and outcomes').waitFor();
  await button(page, 'View weekly reports').click();
  await page.getByRole('table', { name:'Reporting interval, freshness and coverage', exact:true }).waitFor();
  let runtimeDurations;
  if(integrated && journey==='workflow'){
    const reply=await assertStatus(page,'GET','/api/v1/platform/runtime',200,()=>link(page,'Installation administration').click());
    runtimeDurations=(await reply.json()).timings;
    assert.ok(runtimeDurations.length>0,'Actual completed workflow spans must reach the installation projection');
    const table=page.getByRole('table',{name:'Retained operation durations in milliseconds'});
    for(const group of runtimeDurations){
      const row=table.getByRole('row').filter({has:page.getByRole('cell',{name:group.operation,exact:true})});
      await expect(row.getByRole('cell').nth(1)).toHaveText(String(group.samples));
      await expect(row.getByRole('cell').nth(4)).toHaveText(String(group.p95Ms));
      await expect(row.getByRole('cell').nth(8)).toHaveText(group.smallSample?'Yes':'No');
    }
  }
  assert.deepEqual(errors, []);
  return { runs, digest, governance, history, providerEvidence, runtimeDurations };
}

async function team() {
  step = 'owner invites a registered principal';
  const owner = await signIn('owner', 'admin', 'members');
  const page = owner.page;
  let nameReceipt;
  if (integrated) {
    const overview=await signIn('owner','admin','overview');
    await button(overview.page,'View workspace settings').click();
    await overview.page.getByLabel('New workspace display name').fill('Synthetic engineering team');
    nameReceipt=await (await assertStatus(overview.page,'POST',root+'/settings/display-name',201,
      ()=>confirm(overview.page,'Save workspace name'))).json();
    await expect(overview.page.getByRole('region',{name:'Workspace settings'})).toContainText('Synthetic engineering team');
    assert.deepEqual(overview.errors,[]);await overview.context.close();
  }
  await heading(page, 'Members and access').waitFor();
  await page.getByLabel('Verified principal ID').fill(outsider);
  const member = root + '/members/' + outsider;
  await assertStatus(page, 'PUT', member + '/invitation', 204, () => confirm(page, 'Create invitation'));
  await page.getByText('Invitation recorded.', { exact:true }).waitFor();

  step = 'invitee accepts and stays outside Admin';
  const invitee = await signIn('outsider', 'user', 'overview');
  await heading(invitee.page, 'Workspace invitation').waitFor();
  await assertStatus(invitee.page, 'POST', root + '/invitations/accept', 204, () => button(invitee.page, 'Accept invitation').click());
  await heading(invitee.page, 'Engineering overview').waitFor();
  await expect(link(invitee.page, 'Admin mode')).toHaveCount(0);
  const before = await invitee.page.evaluate(async path =>
    (await fetch(path, { credentials:'omit', cache:'no-store' })).status, root + '/members');
  assert.equal(before, 401);

  step = 'delegate and withdraw limited Admin authority on the same signed-in identity';
  const row = page.getByRole('row').filter({ hasText:outsider });
  const manage = row.getByRole('button', { name:/Manage member/ });
  await manage.click();
  step = 'apply the versioned workspace member credit adjustment';
  await page.getByLabel('Credit operation').selectOption({ label:'Enrol pilot credit' });
  await page.getByLabel('Amount in USD').fill('20');
  await page.getByLabel('Reason', { exact:true }).fill('Disposable synthetic team allowance');
  const receipt = await assertStatus(page, 'POST', member + '/credit-adjustments', 200,
    () => confirm(page, 'Apply versioned credit change'));
  assert.equal((await receipt.json()).after.availableUsd, 20);
  step = 'read the enrolled member balance in the existing invitee session';
  const balance = await assertStatus(invitee.page, 'GET', root + '/balance', 200,
    () => link(invitee.page, 'Usage & credits').click());
  assert.equal((await balance.json()).balance.availableUsd, 20);
  step = 'workspace role delegation and withdrawal';
  await assertStatus(page, 'PUT', member + '/role', 204, () => confirm(page, 'Change role'));
  await invitee.page.evaluate(() => window.dispatchEvent(new Event('focus')));
  await link(invitee.page, 'Admin mode').click();
  await heading(invitee.page, 'Workspace overview').waitFor();
  await expect(link(invitee.page, 'Members & access')).toBeVisible();
  await expect(invitee.page.getByLabel('Management credential')).toHaveCount(0);
  await expect(row).toContainText('Administrator');
  await assertStatus(page, 'PUT', member + '/disabled', 204, () => confirm(page, 'Disable membership'));
  await invitee.page.evaluate(() => window.dispatchEvent(new Event('focus')));
  await heading(invitee.page, 'Workspace unavailable').waitFor();
  await expect(link(invitee.page, 'Members & access')).toHaveCount(0);

  step = 'workspace funding and browser read-only configuration ownership';
  await link(page, 'Budgets & usage').click();
  await page.getByLabel('Limit in USD').fill('10');
  let droppedAllowance;
  if(integrated){
    // Intercept a completed stock Worker response before Chromium delivers it to the app.
    const network=await page.context().newCDPSession(page);
    try{
      await network.send('Fetch.enable',{patterns:[{urlPattern:origin+root+'/funding-allowances/*',requestStage:'Response'}]});
      const paused=new Promise(resolve=>network.once('Fetch.requestPaused',resolve));
      await confirm(page,'Register funding allowance');
      const event=await paused;
      assert.equal(event.request.method,'PUT');assert.equal(event.responseStatusCode,204);
      droppedAllowance=event.request.url;
      await network.send('Fetch.failRequest',{requestId:event.requestId,errorReason:'Aborted'});
      await page.getByText(/Retry these values to reconcile the same allowance/).waitFor();
    } finally {await network.detach();}
  }
  const funding = page.waitForResponse(response => new URL(response.url()).pathname.startsWith(root + '/funding-allowances/'));
  await confirm(page, 'Register funding allowance');
  assert.equal((await funding).status(), 204);
  if(integrated)assert.equal((await funding).url(),droppedAllowance);
  await page.getByText('Workspace funding allowance recorded.', { exact:true }).waitFor();
  step = 'prepare a versioned reconciliation backlog rule';
  await link(page, 'Policies & audit').click();
  await page.getByRole('combobox', { name:'Metric', exact:true }).selectOption('ReconciliationBacklog');
  await page.getByLabel('Threshold in metric units').fill('0');
  await button(page, 'Review rule version').click();
  step = 'record the workspace incident rule revision';
  const policy = page.waitForResponse(response => response.request().method() === 'POST' &&
    new URL(response.url()).pathname.startsWith(root + '/observability/policies/'));
  await confirm(page, 'Record policy version');
  const policyResult = await policy;
  assert.equal(policyResult.status(), 204);
  const rule = new URL(policyResult.url()).pathname.split('/').at(-1);
  step = 'observe the evaluated workspace incident';
  await link(page, 'Incidents').click();
  const inspect = page.getByRole('button', { name:'Inspect incident ' + rule.slice(0,8), exact:true });
  await expect.poll(async () => {
    await button(page, 'Refresh incidents').click();
    return inspect.count();
  }, { timeout:18_000 }).toBe(1);
  step = 'open the observed workspace incident';
  await inspect.click();
  step = 'acknowledge the exact observed workspace incident revision';
  await assertStatus(page, 'POST', root + '/observability/incidents/' + rule + '/ack', 204,
    () => confirm(page, 'Acknowledge incident'));
  step = 'read back the acknowledged workspace incident';
  await expect(page.getByRole('table', { name:'Workspace incidents', exact:true })).toContainText('Acknowledged');
  step = 'verify the workspace system settings remain available';
  await link(page, 'System settings').click();
  await heading(page, 'System settings').waitFor();
  await expect(page.getByRole('table', { name:'Platform configuration availability' })).toContainText('Deployment configuration');
  assert.deepEqual(owner.errors, []);
  assert.deepEqual(invitee.errors, []);
  return { nameReceipt, fundingOperation:new URL((await funding).url()).pathname.split('/').at(-1), incidentRule:rule };
}

async function credentialReferences(){
  const provider = 'fixture-local';
  const model = 'fixture-model-v1';
  const qualificationPath = '/api/v1/platform/providers/model-qualification';
  const cataloguePath = '/api/v1/platform/providers/' + provider + '/models';
  const referencePath = '/api/v1/platform/credential-references/';
  const effects = [];
  const fact = (region, label) => region.locator('dt').filter({ hasText:label }).locator('+ dd');
  const providerEvidenceDigests = {};
  const bounded = async (name, reply, keys) => {
    assert.equal(reply.headers()['cache-control'], 'no-store');
    const bytes = await reply.body();
    const evidence = JSON.parse(bytes.toString('utf8'));
    assert.deepEqual(Object.keys(evidence).sort(), [...keys].sort());
    providerEvidenceDigests[name] = createHash('sha256').update(bytes).digest('hex');
    return evidence;
  };
  step = 'read and validate public credential selection';
  const { context, page, errors } = await signIn('owner', 'admin', undefined, observed => observed.on('request', request => {
    const url = new URL(request.url());
    if (url.origin !== origin) return;
    if (url.pathname === qualificationPath || url.pathname === cataloguePath || url.pathname === cataloguePath + '/receipt' ||
        url.pathname.startsWith(referencePath) && url.pathname.endsWith('/custody-verification')) effects.push(url.pathname);
  }));
  const select = page.getByLabel('Enrolled provider');
  await select.selectOption({ label:provider });
  const facts = page.getByRole('region', { name:'Selected credential reference for ' + provider });
  const upstreamUnknown = facts.getByText(/Upstream credential validity, qualification and expiry are unknown/);
  await expect(upstreamUnknown).toBeVisible();
  const ref = await select.inputValue();
  const reply = await assertStatus(page, 'POST', referencePath + ref + '/operations', 200,
    () => button(facts, 'Validate selected credential metadata').click());
  const submitted = reply.request().postDataJSON();
  const receipt = await reply.json();
  assert.equal(receipt.operation, submitted.operation);
  assert.equal(receipt.state, 'selection-validated');
  await expect(facts.getByText('Selected public version and receipt verified.', { exact:true })).toBeVisible();
  step = 'read the exact selected credential recipient digest';
  const recipient = await fact(facts, /^recipient$/i).locator('code').innerText();
  assert.match(recipient, /^[0-9a-f]{64}$/);

  step = 'Admin checks signed model qualification on demand';
  const qualificationPanel = page.getByRole('region', { name:'Model qualification for ' + provider });
  const qualificationAction = button(qualificationPanel, 'Check model qualification for ' + provider);
  const cataloguePanel = page.getByRole('region', { name:'Model catalog for ' + provider });
  const catalogueAction = button(cataloguePanel, 'Discover models for ' + provider);
  const custodyAction = button(facts, 'Verify local credential custody');
  for (const action of [qualificationAction, catalogueAction, custodyAction]) await expect(action).toBeEnabled();
  assert.deepEqual(effects, []);
  const qualificationReply = await assertStatus(page, 'GET', qualificationPath, 200, () => qualificationAction.click());
  assert.deepEqual([...new URL(qualificationReply.url()).searchParams], [['provider', provider]]);
  const modelQualification = await bounded('modelQualification', qualificationReply,
    ['version','provider','model','modelRevision','requirement','status','observedAtUtc','routeStatusExpiresAtUtc']);
  assert.deepEqual([modelQualification.version, modelQualification.provider, modelQualification.model, modelQualification.modelRevision,
    modelQualification.requirement, modelQualification.status], [1, provider, model, 'synthetic-revision', 'independent-review', 'current']);
  assert.ok(Date.parse(modelQualification.observedAtUtc) < Date.parse(modelQualification.routeStatusExpiresAtUtc));
  await expect(fact(qualificationPanel, /^Model$/)).toHaveText(model);
  await expect(fact(qualificationPanel, /^Model revision$/)).toHaveText(modelQualification.modelRevision);
  await expect(fact(qualificationPanel, /^Required qualification$/)).toHaveText('Independent review');
  await expect(fact(qualificationPanel, /^Qualification when checked$/)).toHaveText('Current');
  assert.deepEqual(effects, [qualificationPath]);

  step = 'Admin discovers one exact versioned catalogue receipt';
  const catalogueReply = await assertStatus(page, 'POST', cataloguePath + '/receipt', 200, () => catalogueAction.click());
  assert.equal(catalogueReply.request().postData(), null);
  const discoveryReceipt = await bounded('discoveryReceipt', catalogueReply,
    ['version','provider','models','hasMore','source','observedAtUtc','expiresAtUtc','sourceRevision','pageSha256','receipt']);
  assert.deepEqual([discoveryReceipt.version, discoveryReceipt.provider, discoveryReceipt.models, discoveryReceipt.hasMore,
    discoveryReceipt.source], [1, provider, [{ id:model, model }], false, 'approved-catalogue']);
  const publicPage = { provider, models:discoveryReceipt.models, hasMore:false };
  assert.equal(discoveryReceipt.pageSha256, createHash('sha256').update(JSON.stringify(publicPage)).digest('hex'));
  assert.match(discoveryReceipt.receipt, /^[0-9a-f]{64}$/);
  assert.ok(Date.parse(discoveryReceipt.observedAtUtc) < Date.parse(discoveryReceipt.expiresAtUtc));
  await expect(cataloguePanel.getByRole('cell', { name:model, exact:true })).toHaveCount(2);
  await expect(fact(cataloguePanel, /^Catalogue receipt$/).locator('code')).toHaveText(discoveryReceipt.receipt);
  await expect(fact(cataloguePanel, /^Source$/)).toHaveText('Approved catalogue');
  assert.deepEqual(effects, [qualificationPath, cataloguePath + '/receipt']);

  step = 'Admin verifies custody of the exact selected private version';
  const custodyPath = referencePath + ref + '/custody-verification';
  const custodyReply = await assertStatus(page, 'POST', custodyPath, 200, () => custodyAction.click());
  const custodyRequest = custodyReply.request().postDataJSON();
  const custodyVerification = await bounded('custodyVerification', custodyReply, ['operation','ref','version','receipt','state','upstreamValidity']);
  assert.notEqual(custodyRequest.operation, submitted.operation);
  assert.deepEqual(custodyRequest, { operation:custodyVerification.operation, action:'validate-custody',
    expectedVersion:receipt.version, expectedReceipt:receipt.receipt });
  assert.deepEqual([custodyVerification.ref, custodyVerification.version, custodyVerification.receipt, custodyVerification.state,
    custodyVerification.upstreamValidity], [ref, receipt.version, receipt.receipt, 'custody-verified', 'unknown']);
  await expect(facts.getByText('Local custody verified for this version.', { exact:true })).toBeVisible();
  await expect(upstreamUnknown).toBeVisible();
  assert.deepEqual(effects, [qualificationPath, cataloguePath + '/receipt', custodyPath]);
  assert.deepEqual(errors, []);
  await context.close();
  return { ...receipt, recipient, modelQualification, discoveryReceipt, custodyVerification, providerEvidenceDigests };
}

async function directoryOnboarding() {
  const directory = '/api/v1/session/workspaces';
  step = 'owner discovers personal workspace with current canonical identity';
  const owner = await signIn('owner', 'admin');
  await heading(owner.page, 'Your workspaces').waitFor();
  const refresh = async page => (await (await assertStatus(page, 'GET', directory, 200,
    () => button(page, 'Refresh directory').click())).json()).entries;
  const { observeOperationsEvaluation, expectOperationsEvaluationWithdrawn } = await import('./operations-evaluation-journey.mjs');
  const operationsEvaluationDigests = await observeOperationsEvaluation(owner.page, origin, directoryMaterial.operationsEvaluation,
    stage => { step = stage; });
  step = 'refresh and verify the exact personal workspace membership';
  const initialOwnerEntries = await refresh(owner.page);
  assert.ok(initialOwnerEntries.some(row => row.id === workspace && row.relation === 'active'));
  step = 'submit team workspace creation and receive its 201 receipt';
  const create = owner.page.getByRole('region', {name:'Create a team workspace'});
  await create.getByLabel('Workspace name').fill('Portal team qualification');
  const created = await assertStatus(owner.page, 'POST', '/api/v1/platform/workspaces/changes', 201,
    () => create.getByRole('button',{name:'Create workspace',exact:true}).click());
  step = 'bind the team workspace receipt to the submitted operation and first revision';
  const createdTeam = await created.json();
  assert.equal(createdTeam.operation, created.request().postDataJSON().operation);
  assert.equal(createdTeam.revision, 1);
  step = 'render the created team workspace identifier';
  await expect(create).toContainText(createdTeam.workspace);
  step = 'refresh the directory and verify the exact created team name and active membership';
  const ownerEntries = await refresh(owner.page);
  assert.ok(ownerEntries.some(row => row.id === createdTeam.workspace &&
    row.displayName === 'Portal team qualification' && row.relation === 'active'));
  step = 'open the original workspace overview';
  await button(owner.page, workspace).click();
  await heading(owner.page, 'Workspace overview').waitFor();
  const delegated='/api/v1/configuration/workspaces/'+workspace+'/providers/eligibility';
  step = 'read the installed delegated workspace provider policy';
  const initial=await (await assertStatus(owner.page,'GET',delegated,200,()=>button(owner.page,'View provider policy').click())).json();
  step = 'match the exact headless policy and verify initial inherited eligibility';
  assert.deepEqual(initial,directoryMaterial.cliWorkspacePolicy);
  assert.equal(initial.revision,0);assert.equal(initial.allowedProviderRefs,null);
  assert.ok(initial.eligibleProviderRefs.includes('offline-rehearsal'));
  step = 'submit the explicit empty provider restriction and receive its 200 receipt';
  const restrictionPanel=owner.page.getByRole('region',{name:'Delegated provider eligibility',exact:true});
  for(const provider of initial.eligibleProviderRefs)await restrictionPanel.getByLabel(provider,{exact:true}).uncheck();
  let policyReadStatus;
  const observePolicyRead = response => {
    if (response.url() === origin + delegated && response.request().method() === 'GET')
      policyReadStatus = response.status();
  };
  owner.page.on('response', observePolicyRead);
  let workspaceRestriction;
  try {
    const changed=await assertStatus(owner.page,'POST',delegated,200,()=>confirm(owner.page,'Save provider restriction'));
    step = 'bind the provider restriction receipt to the exact empty selection and operation';
    workspaceRestriction=await changed.json();
    assert.deepEqual(workspaceRestriction.allowedProviderRefs,[]);assert.equal(workspaceRestriction.revision,1);
    assert.equal(workspaceRestriction.operation,changed.request().postDataJSON().operation);
    step = 'render the exact restricted workspace provider policy';
    await expect(restrictionPanel).toContainText('Effective providers: No providers. Policy revision 1.').catch(error => {
      step += ' (automatic policy GET status: ' + (policyReadStatus ?? 'response not observed') + ')';
      throw error;
    });
  } finally {
    owner.page.off('response', observePolicyRead);
  }
  step = 'verify an unrelated user has no workspace directory entries';
  await link(owner.page, 'Members & access').click();
  const outsiderSession = await signIn('outsider', 'user');
  const visitor = outsiderSession.page;
  await visitor.getByText('No workspaces on this page.', { exact:true }).waitFor();
  await expect(button(visitor, workspace)).toHaveCount(0);
  step = 'independent installation grants disclose only the approved host and configuration fields';
  const [configResponse, healthResponse, providersResponse, financeResponse, auditResponse, runtimeResponse, rulesResponse, infraResponse] = await Promise.all([
    visitor.waitForResponse(response => response.url() === origin+'/api/v1/platform/configuration'),
    visitor.waitForResponse(response => response.url() === origin+'/api/v1/platform/observability'),
    visitor.waitForResponse(response => response.url() === origin+'/api/v1/platform/providers'),
    visitor.waitForResponse(response => response.url() === origin+'/api/v1/platform/finance?limit=50'),
    visitor.waitForResponse(response => response.url() === origin+'/api/v1/platform/governance'),
    visitor.waitForResponse(response => response.url() === origin+'/api/v1/platform/runtime'),
    visitor.waitForResponse(response => response.url() === origin+'/api/v1/platform/governance/rules'),
    visitor.waitForResponse(response => response.url() === origin+'/api/v1/platform/infrastructure'),
    link(visitor, 'Installation administration').click(),
  ]);
  for (const reply of [configResponse, healthResponse, providersResponse, financeResponse, auditResponse, runtimeResponse, rulesResponse, infraResponse]) {
    assert.equal(reply.status(), 200);
    assert.match(reply.headers()['cache-control'] ?? '', /no-store/i);
  }
  const config = await configResponse.json();
  const health = await healthResponse.json();
  const runtime=await runtimeResponse.json();
  assert.equal(runtime.state,'retained');assert.equal(runtime.sampleIntervalSeconds,5);
  assert.ok(runtime.samples.length>0 && runtime.samples.length<=60);
  for(const sample of runtime.samples)assert.deepEqual(Object.keys(sample).sort(),
    ['cpuCores','observedAtUtc','queued','reconciliation','residentBytes','running']);
  const common=runtime.samples.find(s=>Object.keys(directoryMaterial.cliRuntime).every(k=>s[k]===directoryMaterial.cliRuntime[k]));
  assert.deepEqual(common,directoryMaterial.cliRuntime);
  const runtimePanel=visitor.getByRole('region',{name:'Installation runtime history'});
  await runtimePanel.getByLabel('Runtime measure').selectOption('residentBytes');
  await runtimePanel.getByText('Resident memory data and accessible chart alternative').click();
  const observed=runtimePanel.getByRole('table',{name:'Resident memory (bytes)'}).getByRole('row').filter({hasText:common.observedAtUtc});
  await expect(observed.filter({hasText:common.residentBytes===null?'Unavailable':String(common.residentBytes)}).first()).toBeVisible();
  const infra=await infraResponse.json(),reference=directoryMaterial.cliInfrastructure;
  for(const field of ['version','revision','owner','execution','readiness'])assert.deepEqual(infra[field],reference[field]);
  const {observedAtUtc:hostTime,...host}=infra.observed;
  const {observedAtUtc:prior,...cliHost}=reference.observed;
  assert.ok(Number.isFinite(Date.parse(hostTime)) && Number.isFinite(Date.parse(prior)));
  assert.deepEqual(host,cliHost);
  assert.deepEqual(infra.readiness,{state:'unverified',maintenanceEvidence:null});
  assert.equal(infra.execution.hostLocation,null);
  assert.equal(infra.execution.memoryLimitBytes,null);
  const inventory=visitor.getByRole('region',{name:'Installation infrastructure'});
  await expect(inventory).toContainText(infra.execution.topology);
  await expect(inventory).toContainText(host.processArchitecture);
  const rules=await rulesResponse.json();
  assert.deepEqual(rules,directoryMaterial.cliRules);
  assert.equal(rules.policyVersion,1);
  assert.equal(new Set(rules.rules.map(row=>row.rule)).size,8);
  const safeguards=visitor.getByRole('table',{name:'Foundational safeguards and consequences'});
  for(const row of rules.rules){
    assert.deepEqual(Object.keys(row).sort(),['consequence','exceptionEligible','rule','version']);
    assert.equal(row.exceptionEligible,false);
    await expect(safeguards.getByRole('row').filter({hasText:row.rule})).toContainText(row.consequence);
  }
  const audit = await auditResponse.json();
  assert.equal(audit.source,'retained-operational-events');
  assert.ok(audit.decisions.length > 0 && audit.decisions.length <= 100);
  assert.equal(typeof audit.hasMore,'boolean');
  const auditRequests = [];
  for (const row of audit.decisions) {
    assert.deepEqual(Object.keys(row).sort(),['artifactDigest','observedAtUtc','outcome','policyDigest','request','rule']);
    auditRequests.push(row.request);
  }
  await expect(visitor.getByRole('table',{name:'Retained installation decisions'})).toContainText(auditRequests[0]);
  let {accounts:globalAccounts,nextAfter} = await financeResponse.json();
  assert.equal(nextAfter,null);
  assert.deepEqual(globalAccounts.map(row => row.id),directoryMaterial.fundingIds);
  for (const account of globalAccounts) {
    const displayed = visitor.getByRole('table',{name:'Global capacity accounts'}).getByRole('row').filter({hasText:account.id});
    await expect(displayed).toContainText(account.resource);
    await expect(displayed).toContainText(account.ceiling);
    await expect(displayed).toContainText(account.consumed);
    await expect(displayed).toContainText(account.reserved);
  }
  const usd = globalAccounts.find(account=>account.id===directoryMaterial.managedUsd);
  assert.deepEqual([usd.managed,usd.ceiling,usd.declaredCeiling,usd.version],[true,'90','100',1]);
  const change = visitor.getByRole('group',{name:'Adjust USD ceiling for '+usd.id});
  await change.getByLabel('New USD ceiling').fill('80.123456');
  const receipt = await (await assertStatus(visitor,'POST','/api/v1/platform/finance/ceiling',201,
    ()=>confirm(visitor,'Change financial ceiling'))).json();
  assert.deepEqual([receipt.version,receipt.account,receipt.ceiling],[2,usd.id,'80.123456']);
  const updated = await (await assertStatus(visitor,'GET','/api/v1/platform/finance',200,
    ()=>button(visitor,'Refresh financial accounts').click())).json();
  globalAccounts=updated.accounts;
  assert.equal(globalAccounts.find(a=>a.id===usd.id).version,2);
  const {providers} = await providersResponse.json();
  assert.ok(providers.length > 0);
  for (const provider of providers) {
    const fields = ['configuredModel','discoveryEnabled','enabled','funding','id','location','modelDiscovery'];
    if (Object.hasOwn(provider, 'discoveryReceiptVersion')) {
      assert.equal(provider.discoveryEnabled, true);
      assert.equal(provider.discoveryReceiptVersion, 1);
      fields.push('discoveryReceiptVersion');
    }
    assert.deepEqual(Object.keys(provider).sort(), fields.sort());
    await expect(visitor.getByRole('table',{name:'Registered providers'})).toContainText(provider.id);
  }
  const discovery = providers.find(provider => provider.id === 'offline-rehearsal');
  assert.equal(discovery.discoveryEnabled, true);
  const versioned = discovery.discoveryReceiptVersion === 1;
  const metadataPath='/api/v1/platform/providers/offline-rehearsal/models' + (versioned ? '/receipt' : '');
  const metadataResponse=await assertStatus(visitor,'POST',metadataPath,200,
    ()=>button(visitor,'Discover models for offline-rehearsal').click());
  assert.equal(metadataResponse.request().postData(),null);
  const modelMetadata=await metadataResponse.json();
  assert.equal(modelMetadata.provider,'offline-rehearsal');
  assert.equal(modelMetadata.hasMore,false);
  assert.equal(modelMetadata.models.length,1);
  assert.equal(modelMetadata.models[0].model,'deterministic-rehearsal-v1');
  assert.deepEqual(Object.keys(modelMetadata.models[0]).sort(),['id','model']);
  const pageFields = ['provider','models','hasMore'];
  if (versioned) {
    assert.equal(modelMetadata.version,1);
    assert.equal(modelMetadata.source,'registered-adapter');
    assert.equal(modelMetadata.expiresAtUtc,null);
    assert.equal(modelMetadata.sourceRevision,null);
    const observed = /^(\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2})(?:\.(\d{1,7}))?(?:Z|\+00:00)$/.exec(modelMetadata.observedAtUtc);
    assert.ok(observed && Number.isFinite(Date.parse(modelMetadata.observedAtUtc)));
    const sha256 = async value => Buffer.from(await crypto.subtle.digest('SHA-256',new TextEncoder().encode(value))).toString('hex');
    const page = {provider:modelMetadata.provider,models:modelMetadata.models.map(({id,model})=>({id,model})),hasMore:modelMetadata.hasMore};
    const pageHash = await sha256(JSON.stringify(page));
    assert.equal(modelMetadata.pageSha256,pageHash);
    const roundtrip = observed[1] + '.' + (observed[2] ?? '').padEnd(7,'0') + '+00:00';
    assert.equal(modelMetadata.receipt,await sha256([
      'model-discovery-v1',directoryMaterial.deployment,'registered-adapter','',roundtrip,'',pageHash
    ].join('\n')));
    const catalogue = visitor.getByRole('region',{name:'Model catalog for offline-rehearsal',exact:true});
    await expect(catalogue.locator('code').filter({hasText:modelMetadata.receipt})).toBeVisible();
    pageFields.push('version','source','observedAtUtc','expiresAtUtc','sourceRevision','pageSha256','receipt');
  }
  assert.deepEqual(Object.keys(modelMetadata).sort(),pageFields.sort());
  await expect(visitor.getByRole('table',{name:'Discovered models for offline-rehearsal'})).toContainText('deterministic-rehearsal-v1');
  assert.deepEqual(Object.keys(config).sort(), ['admissionEnabled','disabledProviders','dispatchEnabled','owner','publicationEnabled','restartRequired','revision']);
  assert.equal(config.owner,'deployment');
  assert.deepEqual([config.admissionEnabled,config.dispatchEnabled,config.publicationEnabled], [false,true,false]);
  assert.equal(config.restartRequired,true);
  assert.match(config.revision,/^[a-f0-9]{64}$/);
  assert.deepEqual(Object.keys(health).sort(),['measurement','observedAtUtc','ready']);
  if (health.measurement !== null) assert.deepEqual(Object.keys(health.measurement).sort(),
    ['busyWorkers','databaseHealth','observedAt','processCpuCores','readyWorkers','residentBytes']);
  await expect(visitor.getByRole('region',{name:'Installation startup configuration'})).toContainText(config.revision);
  await expect(visitor.getByRole('region',{name:'Installation health'})).toBeVisible();
  await expect(link(visitor, 'Members & access')).toHaveCount(0);
  const capabilities = '/api/v1/session/capabilities';
  const recheck = () => visitor.evaluate(() => window.dispatchEvent(new Event('focus')));
  const active = await (await assertStatus(visitor,'GET',capabilities,200,recheck)).json();
  assert.equal(active.principal, outsider);
  assert.equal(active.workspace,null);
  assert.deepEqual(active.installationGrants.map(grant => grant.operation).sort(),['installation.configuration.plan','installation.configuration.read','installation.finance.manage','installation.finance.read','installation.governance.read','installation.infrastructure.read','installation.observability.read','installation.providers.discover','installation.providers.read','installation.runtime.read']);
  assert.ok(active.installationGrants.every(grant => grant.scope === 'installation' && grant.revision === directoryMaterial.revision));

  step = 'read-only startup controls preview and independent reread of unchanged applied policy';
  const preview = visitor.getByRole('form',{name:'Preview startup configuration'});
  await preview.getByLabel('Admission',{exact:true}).setChecked(!config.admissionEnabled);
  const result = await (await assertStatus(visitor,'POST','/api/v1/platform/configuration/plan',200,
    () => button(preview,'Preview changes').click())).json();
  assert.deepEqual(result.current,config);
  assert.equal(result.proposed.admissionEnabled,!config.admissionEnabled);
  assert.deepEqual(result.changedFields,['admissionEnabled']);
  assert.equal(result.requiresRestart,true);
  await expect(preview).toContainText(result.proposed.revision);
  const unchanged = await (await assertStatus(visitor,'GET','/api/v1/platform/configuration',200,recheck)).json();
  assert.deepEqual(unchanged,config);
  step = 'same session loses installation projections after a fixture-owned policy withdrawal';
  renameSync(directoryMaterial.withdrawn, directoryMaterial.active);
  const { dotnet, workerAssembly, deployment, active:grantFile, initialActivation, nextRevision } = directoryMaterial;
  const operator = (...args) => spawnSync(dotnet,[workerAssembly,'installation-grants',...args],{encoding:'utf8',timeout:20_000,
    env:{HOME:process.env.HOME,PATH:process.env.PATH,DOTNET_CLI_TELEMETRY_OPTOUT:'1'}});
  const activate = () => operator('activate',grantFile,deployment,initialActivation,nextRevision);
  const activation = activate();
  assert.equal(activation.status,0,'Disposable grant withdrawal activation failed');
  const currentActivation = activation.stdout.trim();
  assert.match(currentActivation,/^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/);
  assert.notEqual(currentActivation,initialActivation);
  const replay = activate(), readback = operator('status',grantFile,deployment);
  for (const result of [replay,readback]) {
    assert.equal(result.status,0);
    assert.equal(result.stdout.trim(),currentActivation);
  }
  const revoked = await (await assertStatus(visitor,'GET',capabilities,200,recheck)).json();
  assert.deepEqual(revoked.installationGrants, []);
  await expect(visitor.getByRole('region',{name:'Installation startup configuration'})).toHaveCount(0);
  await expect(visitor.getByRole('region',{name:'Installation health'})).toHaveCount(0);
  await expect(runtimePanel).toHaveCount(0);
  await expect(visitor.getByRole('region',{name:'Registered providers'})).toHaveCount(0);
  await expect(visitor.getByRole('region',{name:'Global financial accounts'})).toHaveCount(0);
  await expect(visitor.getByRole('region',{name:'Recent installation governance decisions'})).toHaveCount(0);
  await expect(safeguards).toHaveCount(0);
  await expect(inventory).toHaveCount(0);
  step = 'same browser installation session hides the withdrawn operations panels';
  await owner.page.bringToFront();
  await assertStatus(owner.page, 'GET', capabilities, 200,
    () => owner.page.evaluate(() => window.dispatchEvent(new Event('focus'))));
  await link(owner.page, 'Switch workspace').click();
  await expectOperationsEvaluationWithdrawn(owner.page);
  await button(owner.page, workspace).click();
  await heading(owner.page, 'Workspace overview').waitFor();
  await link(owner.page, 'Members & access').click();
  await visitor.bringToFront();
  await link(visitor,'User mode').click();
  step = 'invitation alters directory but engineering content requires acceptance';
  await owner.page.getByLabel('Verified principal ID').fill(outsider);
  const member = root + '/members/' + outsider;
  await assertStatus(owner.page, 'PUT', member + '/invitation', 204, () => confirm(owner.page, 'Create invitation'));
  assert.deepEqual(await refresh(visitor), [{ id:workspace, relation:'invited', membershipRevision:1 }]);
  await button(visitor, workspace).click();
  await heading(visitor, 'Workspace invitation').waitFor();
  await expect(link(visitor, 'My work')).toHaveCount(0);
  await assertStatus(visitor, 'POST', root + '/invitations/accept', 204, () => button(visitor, 'Accept invitation').click());
  await heading(visitor, 'Engineering overview').waitFor();
  await expect(link(visitor, 'Admin mode')).toHaveCount(0);

  step = 'provider delegation rejects invalid expiry and reconciles the command without replacing the target';
  const recipientRoute = root + '/delegations/provider-eligibility';
  const recipientPanel = visitor.getByRole('region', { name:'My delegated provider eligibility', exact:true });
  await assertStatus(visitor, 'GET', recipientRoute, 404, () => button(recipientPanel, 'View delegated providers').click());
  renameSync(directoryMaterial.recipientOuter, grantFile);
  const recipientAuthority = operator('activate', grantFile, deployment, currentActivation, directoryMaterial.recipientOuterRevision);
  assert.equal(recipientAuthority.status, 0, 'Disposable exact-workspace delegation envelope activation failed');
  const activeDelegation = recipientAuthority.stdout.trim();
  assert.match(activeDelegation, /^[a-f0-9-]{36}$/u);
  await link(owner.page, 'Overview').click();
  const grantPanel = owner.page.getByRole('region', { name:'Manage workspace provider read grants', exact:true });
  await grantPanel.getByLabel('Member principal UUID').fill(outsider);
  const targetRoute = root + '/delegations/' + outsider;
  const state = await (await assertStatus(owner.page, 'GET', targetRoute, 200,
    () => button(grantPanel, 'Read member delegation').click())).json();
  assert.equal(state.revision, 0);
  await grantPanel.getByLabel('Optional expiry in UTC').fill('2000-01-01T00:00:00Z');
  const changeRoute = root + '/delegations/changes';
  const rejected = await assertStatus(owner.page, 'POST', changeRoute, 422,
    () => button(grantPanel, 'Grant provider read').click());
  const reviewed = await (await assertStatus(owner.page, 'GET', targetRoute, 200,
    () => button(grantPanel, 'Refresh recorded delegation and edit').click())).json();
  assert.equal(reviewed.revision, 0);
  await grantPanel.getByLabel('Optional expiry in UTC').fill('');
  const grant = await (await assertStatus(owner.page, 'POST', changeRoute, 201,
    () => button(grantPanel, 'Grant provider read').click())).json();
  assert.deepEqual([grant.workspace, grant.principal, grant.revision], [workspace, outsider, 1]);
  assert.notEqual(rejected.request().postDataJSON().operation, grant.operation);
  const scopedRead = await (await assertStatus(visitor, 'GET', recipientRoute, 200,
    () => button(recipientPanel, 'Refresh delegated providers').click())).json();
  assert.deepEqual(scopedRead, { workspace, policyRevision:1, effectiveProviderRefs:[] });
  await expect(recipientPanel).toContainText('No effective provider references.');

  step = 'recipient provider read loses authority on explicit withdrawal';
  await button(grantPanel, 'Review another change').click();
  const withdrawal = await (await assertStatus(owner.page, 'POST', changeRoute, 201,
    () => button(grantPanel, 'Withdraw provider read').click())).json();
  assert.deepEqual([withdrawal.workspace, withdrawal.principal, withdrawal.revision], [workspace, outsider, 2]);
  await assertStatus(visitor, 'GET', recipientRoute, 404, () => button(recipientPanel, 'Refresh delegated providers').click());
  renameSync(directoryMaterial.revokedAfterDelegation, grantFile);
  const restoredWithdrawal = operator('activate', grantFile, deployment, activeDelegation, nextRevision);
  assert.equal(restoredWithdrawal.status, 0, 'Disposable installation grant withdrawal restore failed');
  await link(owner.page, 'Members & access').click();
  const recipientDelegation = { grant, withdrawal, rejected:rejected.request().postDataJSON().operation };

  await link(visitor, 'Switch workspace').click();
  assert.deepEqual(await refresh(visitor), [{ id:workspace, relation:'active', membershipRevision:2 }]);
  step = 'owner withdraws membership and active session loses directory and direct entry';
  const members = owner.page.getByRole('region', { name:'Workspace members', exact:true });
  await button(members, 'Refresh').click();
  const row = members.getByRole('row').filter({ hasText:outsider });
  await expect(row).toContainText('Active');
  await row.getByRole('button', { name:/Manage member/ }).click();
  await assertStatus(owner.page, 'PUT', member+'/disabled', 204, () => confirm(owner.page, 'Disable membership'));
  assert.deepEqual(await refresh(visitor), []);
  await expect(button(visitor, workspace)).toHaveCount(0);
  await visitor.getByLabel('Workspace ID').fill(workspace);
  await assertStatus(visitor, 'GET', root + '/membership', 404, () => button(visitor, 'Open workspace').click());
  await heading(visitor, 'Workspace unavailable').waitFor();
  await expect(link(visitor, 'My work')).toHaveCount(0);
  assert.deepEqual(owner.errors, []);
  assert.deepEqual(outsiderSession.errors, []);
  return { ownerEntries, createdTeam, workspaceRestriction, recipientDelegation, globalAccounts, auditRequests, modelMetadata, runtimeSamples:runtime.samples, ceilingOperation:receipt.operation, operationsEvaluationDigests };
}

async function personalBootstrap() {
  step = 'ordinary and owner-bound interactive authentication on a fresh installation';
  const {page, errors} = await signIn('owner','user');
  const panel = page.getByRole('region',{name:'Personal installation setup'});
  const verify = () => button(panel,'Verify owner and check setup').click();
  const status = '/api/v1/bootstrap/status';
  const before = await (await assertStatus(page,'GET',status,200,verify)).json();
  assert.equal(before.state,'unclaimed');
  assert.equal(before.revision,0);
  await panel.getByLabel('Personal workspace name').fill('Synthetic personal workspace');
  step = 'same owner reconfirms and Worker creates a single personal workspace';
  const claim = await (await assertStatus(page,'POST','/api/v1/bootstrap/personal-workspace',200,
    () => button(panel,'Verify owner and create workspace').click())).json();
  assert.equal(claim.owner,before.owner);
  assert.equal(claim.state,'claimed');
  await expect(panel).toContainText(claim.receipt);
  const membership = await (await assertStatus(page,'GET','/api/v1/workspaces/'+claim.workspace+'/membership',200,
    () => button(panel,'Open personal workspace').click())).json();
  assert.equal(membership.principal,claim.owner);
  assert.equal(membership.revision,1);
  const settings = await (await assertStatus(page,'GET','/api/v1/workspaces/'+claim.workspace+'/settings',200,
    () => button(page,'View workspace settings').click())).json();
  assert.deepEqual(settings,{workspace:claim.workspace,revision:1,ownership:'bootstrap',displayName:'Synthetic personal workspace'});
  await expect(page.getByRole('region',{name:'Workspace settings'})).toContainText(settings.displayName);
  await expect(link(page,'Admin mode')).toBeVisible();
  await link(page,'Switch workspace').click();
  await expect(button(page,'Open default personal workspace')).toBeVisible();
  await expect(button(page,'Synthetic personal workspace')).toBeVisible();
  const after = await (await assertStatus(page,'GET',status,200,verify)).json();
  assert.deepEqual(after,{ state:'claimed', owner:claim.owner, revision:1, personalWorkspace:claim.workspace, readinessReceipt:claim.receipt });
  await expect(panel.getByLabel('Personal workspace name')).toHaveCount(0);
  assert.deepEqual(errors,[]);
  return { workspace:claim.workspace, receipt:claim.receipt };
}

async function managedLifecycle() {
  step = 'inspect the running managed policy';
  const {page, errors} = await signIn('owner','admin');
  const state = await (await assertStatus(page,'GET','/api/v1/platform/configuration/lifecycle',200,
    () => button(page,'View configuration lifecycle').click())).json();
  assert.equal(state.owner,'managed');
  if (journey === 'managed-loaded') {
    await expect(page.getByText('Selected settings loaded by this Worker.')).toBeVisible();
    assert.deepEqual(errors,[]);
    return state;
  }
  await page.getByLabel('Allow admission').uncheck();
  const event = await (await assertStatus(page,'POST','/api/v1/platform/configuration/stage',201,
    () => confirm(page,'Stage settings'))).json();
  await button(page,'Activate staged settings').waitFor();
  assert.deepEqual(errors,[]);
  return event;
}

async function executionProfile() {
  step = 'inspect the active execution profile in the production portal';
  const {page,errors} = await signIn('owner','admin');
  const panel = page.getByRole('region',{name:'Engineering execution'});
  const endpoint = '/api/v1/configuration/installation/execution/engineering';
  const observed = await (await assertStatus(page,'GET',endpoint,200,
    () => button(panel,'Refresh execution').click())).json();
  if (journey === 'engineering-execution-declare') {
    await panel.getByLabel('Approved execution variant').selectOption(generationMaterial.alternate);
    const declaration = await (await assertStatus(page,'POST',endpoint+'/declare',201,
      () => confirm(page,'Declare execution variant'))).json();
    await button(panel,'Activate execution variant').waitFor();
    assert.deepEqual(errors,[]);
    return declaration;
  }
  await expect(panel).toContainText(observed.running.mechanism);
  assert.deepEqual(errors,[]);
  return observed;
}

async function engineeringGeneration() {
  step = 'sign in and inspect the actual registered engineering generation';
  const {page,errors} = await signIn('owner','admin');
  const panel = page.getByRole('region',{name:'Engineering generations'});
  await panel.getByLabel('Approved engineering generation').waitFor();
  const snapshot = await (await assertStatus(page,'GET','/api/v1/platform/engineering/generations',200,
    () => button(panel,'Refresh engineering generations').click())).json();
  assert.equal(snapshot.inventory,generationMaterial.inventory);
  assert.deepEqual(snapshot.generations.map(item=>item.generation).sort(),[generationMaterial.primary,generationMaterial.alternate].sort());
  for (const selection of snapshot.generations) {
    const permitted=['generation','revision','profile','routing','execution','roles','providers'].sort();
    assert.deepEqual(Object.keys(selection).sort(),permitted);
    for (const row of selection.providers)
      assert.deepEqual(Object.keys(row).sort(),['id','model','enabled','funding','location'].sort());
  }
  if (journey !== 'engineering-stage') {
    await expect(panel.getByText('Selected engineering generation is loaded.')).toBeVisible();
    assert.deepEqual(errors,[]);return snapshot;
  }
  await panel.getByLabel('Approved engineering generation').selectOption(generationMaterial.alternate);
  await expect(panel.getByRole('table',{name:'Generation providers'})).toBeVisible();
  const staged = await (await assertStatus(page,'POST','/api/v1/platform/engineering/stage',201,
    ()=>confirm(page,'Stage engineering generation'))).json();
  await button(panel,'Activate engineering generation').waitFor();
  assert.deepEqual(errors,[]);return staged;
}

async function engineeringRouting() {
  step = 'read authoritative routing and named roles in the installed Admin';
  const {page, errors} = await signIn('owner', 'admin');
  const panel = page.getByRole('region', {name:'Engineering routing', exact:true});
  const endpoint = '/api/v1/configuration/installation/routing/engineering';
  const state = await (await assertStatus(page, 'GET', endpoint, 200, () => button(panel, 'Refresh routing').click())).json();
  step = 'verify the installed preferred provider and named role bindings';
  const preference = panel.locator('dl > div').filter({has:page.getByText('Preferred Provider', {exact:true})});
  await expect(preference.locator('dd')).toHaveText(state.routeOrder.preferredProvider);
  const roles = panel.getByRole('table', {name:'Running role bindings', exact:true});
  for (const role of ['author', 'review']) {
    const bindings = state.roleBindings.filter(binding => binding.role === role);
    assert.equal(bindings.length, 1);
    const row = roles.getByRole('row').filter({has:page.getByRole('cell', {name:role, exact:true})});
    await expect(row.getByRole('cell').nth(1)).toHaveText(bindings[0].provider);
  }
  assert.deepEqual(errors, []);
  if (journey === 'engineering-routing-restored') return state;
  step = 'select the exact approved routing variant in Admin';
  const target = journey === 'engineering-routing-declare' ? generationMaterial.alternate : generationMaterial.primary;
  assert.deepEqual(state.choices.map(choice => choice.generation), [target]);
  await panel.getByRole('combobox', { name:'Approved routing variant', exact:true }).selectOption(target);
  step = 'submit and read the approved routing declaration';
  const receipt = await (await assertStatus(page, 'POST', endpoint + '/declare', 201,
    () => confirm(page, 'Declare routing variant'))).json();
  step = 'show activation after the exact routing declaration';
  await button(panel, 'Activate routing variant').waitFor();
  assert.deepEqual(errors, []);
  return journey === 'engineering-routing-declare' ? receipt : {running:state, declaration:receipt};
}

async function terminalReceipt() {
  step = 'resolve the exact held execution receipt in Admin';
  const personal= integrated ? await signIn('owner','user','runs/'+task+'/'+recovery.job) : null;
  let unresolved;
  if(personal){
    const selected=await assertStatus(personal.page,'GET',root+'/self/unresolved',200,
      ()=>button(personal.page,'Unresolved dispatches').click());
    unresolved=(await selected.json()).rows;
    assert.equal(unresolved.length,1);assert.equal(unresolved[0].job,recovery.job);assert.equal(unresolved[0].dispatch,recovery.dispatch);
    await expect(personal.page.getByRole('table',{name:'Personal dispatches requiring reconciliation'})).toContainText(recovery.dispatch);
  }
  const { page, errors } = await signIn('owner', 'admin', 'recovery');
  await heading(page, 'Workspace recovery').waitFor();
  const row = page.getByRole('row').filter({ hasText:recovery.job });
  await expect(row).toContainText(recovery.dispatch);
  await row.getByRole('button', { name:'Inspect receipt', exact:true }).click();
  const billing=journey==='billing-recovery';
  const path=billing?'/api/v1/platform/billing/reconciliation':root+'/reconciliation/'+recovery.job+'/receipts/'+recovery.dispatch;
  const response=await assertStatus(page,'POST',path,200,()=>confirm(page,billing?'Reconcile recorded billing receipt':'Apply recorded receipt'));
  const version=billing?response.request().postDataJSON().expectedVersion:Number(new URL(response.url()).searchParams.get('version'));
  if(billing)assert.deepEqual(response.request().postDataJSON(),{version:1,operation:recovery.dispatch,workspace,job:recovery.job,
    receipt:recovery.dispatch,expectedVersion:recovery.version,reason:'terminal-receipt'});
  assert.equal(version, recovery.version);
  const result = await response.json();
  assert.equal(result.status, 'Applied');
  await expect(row).toHaveCount(0);
  if(personal){
    await assertStatus(personal.page,'GET',root+'/self/unresolved',200,()=>button(personal.page,'Refresh unresolved dispatches').click());
    await expect(personal.page.getByText('No attributed dispatches currently require reconciliation for this run.')).toBeVisible();
    assert.deepEqual(personal.errors,[]);await personal.context.close();
  }
  assert.deepEqual(errors, []);
  return { version, state:result.state };
}

async function fundingAllocations() {
  step = 'read enrolled metered allocations in Admin';
  const { first, second } = fundingMaterial;
  const { page, errors } = await signIn('owner', 'admin');
  const panel = page.getByRole('region', {name:'Workspace funding allocations', exact:true});
  const table = panel.getByRole('table', {name:'Current workspace allocations in USD', exact:true});
  const path = '/api/v1/configuration/installation/funding/metered';
  const balances = workspace => table.getByRole('row').filter({
    has:page.locator('code').filter({hasText:new RegExp('^' + workspace + '$')})
  });
  const submit = async () => {
    const response = await assertStatus(page, 'POST', path, 201, () => confirm(page, 'Apply funding allocation'));
    return {command:response.request().postDataJSON(), receipt:await response.json()};
  };
  const checkRow = async (workspace, ceiling, held) => {
    const row = balances(workspace);
    await expect(row.getByRole('cell').nth(1)).toHaveText(ceiling);
    await expect(row.getByRole('cell').nth(2)).toHaveText('0');
    await expect(row.getByRole('cell').nth(3)).toHaveText(held);
  };

  if (journey === 'funding-create') {
    step = 'create the first exact enrolled allocation';
    await panel.getByLabel('Destination workspace').selectOption(first);
    await panel.getByLabel('Amount in USD').fill('60');
    const source = await submit();
    step = 'verify the first committed workspace allocation row';
    await checkRow(first, '60', '0');
    step = 'create the second enrolled allocation from the updated version';
    await panel.getByLabel('Destination workspace').selectOption(second);
    await panel.getByLabel('Amount in USD').fill('30');
    const destination = await submit();
    step = 'verify the second committed workspace allocation row';
    await checkRow(second, '30', '0');
    assert.deepEqual(errors, []);
    return [source, destination];
  }
  await checkRow(first, '60', '55');
  await checkRow(second, '30', '0');
  if (journey === 'funding-restarted') {
    step = 'read restored caps and retained holds after restart';
    assert.deepEqual(errors, []);
    return await Promise.all([first, second].map(async workspace => {
      const cells = balances(workspace).getByRole('cell');
      await expect(cells).toHaveCount(4);
      return [await cells.first().locator('code').textContent(),
        ...await Promise.all([1, 2, 3].map(index => cells.nth(index).textContent()))];
    }));
  }
  step = 'transfer exact USD without reducing established held exposure';
  await panel.getByLabel('Allocation action').selectOption('transfer');
  await panel.getByLabel('Source workspace').selectOption(first);
  await panel.getByLabel('Destination workspace').selectOption(second);
  await panel.getByLabel('Amount in USD').fill('1.125001');
  const moved = await submit();
  await checkRow(first, '58.874999', '55');
  await checkRow(second, '31.125001', '0');
  step = 'reverse the exact latest transfer with retained exposure';
  await panel.getByLabel('Allocation action').selectOption('reverse');
  const reversed = await submit();
  await checkRow(first, '60', '55');
  await checkRow(second, '30', '0');
  assert.deepEqual(errors, []);
  return [moved, reversed];
}

const stop = async () => {
  await browser?.close().catch(() => undefined);
  process.exit(130);
};
process.once('SIGINT', stop);
process.once('SIGTERM', stop);

try {
  browser = await chromium.launch({ args:['--ignore-certificate-errors-spki-list=' + spki], timeout:15_000 });
  const journeys = { workflow, team, credentials:credentialReferences, 'billing-recovery':terminalReceipt, publication:workflow, recovery:terminalReceipt, directory:directoryOnboarding, bootstrap:personalBootstrap, 'managed-stage':managedLifecycle, 'managed-loaded':managedLifecycle, 'engineering-execution-declare':executionProfile, 'engineering-execution-loaded':executionProfile, 'engineering-stage':engineeringGeneration, 'engineering-loaded':engineeringGeneration, 'engineering-restored':engineeringGeneration };
  journeys['personal-evidence'] = async () => {
    step = 'same-run personal incident and separately reconciled receipt';
    const { inspectPersonalEvidence } = await import('./personal-incident-journey.mjs');
    return inspectPersonalEvidence({ signIn, assertStatus, button, expect, assert, workspace, task, recovery });
  };
  for (const phase of ['create', 'transfer', 'restarted']) journeys['funding-' + phase] = fundingAllocations;
  for (const phase of ['declare', 'reverse', 'restored']) journeys['engineering-routing-' + phase] = engineeringRouting;
  step = 'journey selection';
  assert.ok(Object.hasOwn(journeys, journey));
  const result = await journeys[journey]();
  process.stdout.write(JSON.stringify(result));
} catch (error) {
  if (!browser && step === 'Chromium launch') {
    process.stderr.write('V061_BROWSER_STARTUP_BLOCKED\n');
    process.exitCode = 75;
  } else {
    process.stderr.write('Journey check: ' + step + ' (' + error.name + ')\n');
    process.exitCode = 1;
  }
} finally {
  await browser?.close();
}
