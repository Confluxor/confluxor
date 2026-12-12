import assert from 'node:assert/strict';
import { createHash, randomUUID } from 'node:crypto';
import { readFileSync, renameSync, writeFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { spawnSync } from 'node:child_process';
import { setTimeout as pause } from 'node:timers/promises';

// Same Worker console, PKCE and SPKI seam as baseline-journey.mjs. Only the synthetic issuer is routed.
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE);
const input = JSON.parse(readFileSync(0, 'utf8'));
const { origin, issuer, resource, workspace, principal, profile, project, task, ownerToken, adminToken, outsiderToken,
  spki, psql, scmState, scmRequests, scmWrites, scmPulls } = input;
assert.equal(new URL(origin).hostname, '127.0.0.1');
assert.equal(new URL(issuer).hostname, 'issuer.fixture.invalid');
const api = '/api/v1/workspaces/' + workspace;
const intake = api + '/engineering/intents';
const directive = '{"operation":"include-lower-bound","path":"src/range.py","function":"in_range"}';
const button = (page, name) => page.getByRole('button', { name, exact: true });
const heading = (page, name) => page.getByRole('heading', { name, exact: true });
const seen = [];
let step = 'native Chromium startup';
let browser;

function effects() {
  const tables = ['orchestration.engineering_run_intents', 'orchestration.engineering_source_baselines',
    'orchestration.scheduled_jobs', 'accounting.resource_reservations', 'accounting.settlement_events'];
  const sql = 'SELECT ' + tables.map(table => '(SELECT count(*) FROM ' + table + ')').join(',');
  const result = spawnSync(psql, ['-qAtX', '-v', 'ON_ERROR_STOP=1', '-c', sql], {
    encoding: 'utf8', timeout: 5_000,
    // The Python driver supplies only its private Unix socket and disposable PostgreSQL database.
    env: { ...process.env, PGDATABASE: 'orchestrix_test', PGCONNECT_TIMEOUT: '2' },
  });
  assert.equal(result.status, 0, 'disposable database oracle');
  return result.stdout.trim();
}

const json = file => JSON.parse(readFileSync(file, 'utf8'));
const requests = () => readFileSync(scmRequests, 'utf8').split('\n').filter(line => line === 'POST /repos/team/source/pulls').length;
const gitWrites = () => readFileSync(scmWrites, 'utf8').trim().split('\n').filter(Boolean).length;
const statusAnd = async (page, method, path, expected, action) => {
  const received = page.waitForResponse(response => {
    const url = new URL(response.url());
    return url.origin === origin && url.pathname === path && response.request().method() === method;
  }, { timeout: 160_000 });
  const [response] = await Promise.all([received, action()]);
  assert.equal(response.status(), expected, 'unexpected stock response status');
  return response;
};
const confirm = async (page, name) => {
  await button(page, name).click();
  await button(page.getByRole('dialog', { name, exact: true }), 'Confirm').click();
};
const fixtureRequest = (page, path, method, token) => page.evaluate(async ({ path, method, token }) => {
  // Use the browser's pinned TLS transport even for fixture-issued mutation and negative controls.
  const response = await fetch(path, { method, headers: { Authorization: 'Bearer ' + token }, redirect: 'error' });
  return { status: response.status, data: response.ok && response.status !== 204 ? await response.json() : null };
}, { path, method, token });
async function signIn() {
  const context = await browser.newContext({ serviceWorkers: 'block' });
  let pending;
  let verified = 0;
  await context.route('**/*', async route => {
    const request = route.request();
    const url = new URL(request.url());
    if (url.origin === origin) return route.continue();
    if (url.origin !== new URL(issuer).origin) return route.abort();
    const headers = { 'Access-Control-Allow-Origin': origin, 'Cache-Control': 'no-store' };
    if (url.href === issuer + 'discovery') return route.fulfill({ headers, json: {
      issuer, authorization_endpoint: issuer + 'authorize', token_endpoint: issuer + 'token',
      code_challenge_methods_supported: ['S256'],
    } });
    if (url.pathname === '/authorize') {
      const redirect = origin + '/console/callback';
      assert.equal(url.searchParams.get('redirect_uri'), redirect);
      assert.equal(url.searchParams.get('client_id'), 'fixture-cli');
      assert.equal(url.searchParams.get('resource'), resource);
      assert.equal(url.searchParams.get('code_challenge_method'), 'S256');
      pending = { code: randomUUID(), challenge: url.searchParams.get('code_challenge') };
      const callback = new URL(redirect);
      callback.search = new URLSearchParams({ code: pending.code, state: url.searchParams.get('state') });
      return route.fulfill({ status: 302, headers: { ...headers, location: callback.href } });
    }
    if (url.pathname === '/token' && request.method() === 'POST') {
      const form = new URLSearchParams(request.postData());
      assert.equal(form.get('code'), pending?.code);
      assert.equal(createHash('sha256').update(form.get('code_verifier')).digest('base64url'), pending.challenge);
      pending = undefined;
      verified++;
      return route.fulfill({ headers, json: { access_token: ownerToken, token_type: 'Bearer', expires_in: 240 } });
    }
    return route.abort();
  });
  const page = await context.newPage();
  page.on('pageerror', error => seen.push(error.name));
  await page.goto(origin + '/console/user/' + workspace + '/tasks/' + task);
  const popup = page.waitForEvent('popup');
  await button(page, 'Sign in').click();
  await popup;
  await button(page, 'Project intent for this task').waitFor();
  assert.equal(verified, 1);
  return page;
}

async function choose(page, open) {
  await button(page, open).click();
  await page.getByRole('combobox', { name: 'Project', exact: true }).selectOption(project);
  await page.getByRole('combobox', { name: 'Code profile revision' }).selectOption(profile + ':1');
  await page.getByRole('combobox', { name: 'Intent mode' }).selectOption('Build');
}

try {
  browser = await chromium.launch({ args: ['--ignore-certificate-errors-spki-list=' + spki], timeout: 15_000 });
  step = 'ordinary engineer signs in to Worker-served /console';
  const page = await signIn();
  const membership = await fixtureRequest(page, api + '/membership', 'GET', ownerToken);
  assert.equal(membership.status, 200);
  assert.equal(membership.data.principal, principal);
  assert.equal(membership.data.role, 0);

  step = 'stale task revision held through genuine browser POST';
  const currentTask = await fixtureRequest(page, api + '/backlog/' + task, 'GET', ownerToken);
  assert.equal(currentTask.status, 200);
  const originalRevision = currentTask.data.revision;
  await choose(page, 'Project intent for this task');
  const beforeStale = effects();
  // Advance the assignment revision after the form displays the original task.
  const revised = await fixtureRequest(page, api + '/backlog/' + task + '/assignment?' +
    new URLSearchParams({ owner: principal, revision: originalRevision }), 'PUT', adminToken);
  assert.equal(revised.status, 204);
  const after = await fixtureRequest(page, api + '/backlog/' + task, 'GET', ownerToken);
  assert.notEqual(after.data.revision, originalRevision);
  const stale = await statusAnd(page, 'POST', intake, 404, () => confirm(page, 'Record provisional intent'));
  assert.equal(stale.request().postDataJSON().expectedTaskRevision, originalRevision);
  assert.equal(stale.request().postDataJSON().importedTask, task);
  assert.equal(effects(), beforeStale);
  assert.equal(await button(page, 'Acquire registered remote Git source').count(), 0);

  step = 'fresh direct prompt through shipped Projects entry';
  await page.getByRole('link', { name: 'Projects', exact: true }).click();
  await heading(page, 'Projects').waitFor();
  await choose(page, 'Project intent from a prompt');
  await page.getByLabel('Engineering prompt').fill(directive);
  const fresh = await statusAnd(page, 'POST', intake, 201, () => confirm(page, 'Record provisional intent'));
  const command = fresh.request().postDataJSON();
  const intent = await fresh.json();
  assert.deepEqual(command, { operation: command.operation, project, profile, profileRevision: 1, mode: 'Build', prompt: directive });
  for (const id of [command.operation, intent.task, intent.run]) assert.match(id, /^[0-9a-f-]{36}$/i);
  assert.notEqual(intent.task, task);
  assert.equal(intent.state, 'AwaitingSourceAndAuthority');
  const selected = intake + '/' + command.operation;

  step = 'second authenticated member cannot consume the fresh operation';
  const beforeForeign = effects();
  assert.equal((await fixtureRequest(page, api + '/membership', 'GET', outsiderToken)).status, 200);
  for (const phase of ['source', 'execute']) {
    assert.equal((await fixtureRequest(page, selected + '/' + phase, 'POST', outsiderToken)).status, 404);
  }
  assert.equal(effects(), beforeForeign);

  step = 'source seal followed by exact qualified Build and protected candidate';
  const sealed = await statusAnd(page, 'POST', selected + '/source', 200, () => confirm(page, 'Acquire registered remote Git source'));
  assert.equal((await sealed.json()).run, intent.run);
  await statusAnd(page, 'POST', selected + '/execute', 202, () => confirm(page, 'Queue remote Build'));
  const verified = heading(page, 'Verified remote Build candidate');
  for (let attempt = 0; attempt < 80 && !await verified.isVisible(); attempt++) {
    await pause(1_000);
    const refresh = button(page, 'Refresh remote candidate');
    if (await refresh.isEnabled({ timeout: 500 }).catch(() => false)) await refresh.click();
  }
  await verified.waitFor({ timeout: 5_000 });
  assert.equal(await page.getByText('python-boundaries', { exact: true }).count(), 1);

  step = 'exact review, separate approval, lost publish response and reconciliation';
  const publication = api + '/backlog/' + intent.task + '/runs/' + intent.run + '/candidate/publication';
  const prepared = await statusAnd(page, 'GET', publication, 200, () => button(page, 'Load candidate and manifest').click());
  const manifest = await prepared.json();
  assert.equal(manifest.manifest.run, intent.run);
  assert.equal(manifest.manifest.task, intent.task);
  assert.match(manifest.digest, /^[0-9a-f]{64}$/i);
  await page.getByRole('checkbox', { name: /reviewed this exact manifest/i }).check();
  const approved = publication + '/' + manifest.digest;
  assert.equal(requests(), 0);
  await statusAnd(page, 'POST', approved + '/approve', 202, () => button(page, 'Approve exact manifest').click());
  assert.equal(requests(), 0);
  const stateTemporary = scmState + '.portal-staged';
  writeFileSync(stateTemporary, JSON.stringify({ ...json(scmState), loseNextDraftReply: true }), { mode: 0o600 });
  renameSync(stateTemporary, scmState);
  await statusAnd(page, 'POST', approved + '/publish', 503, () => confirm(page, 'Publish approved draft'));
  assert.equal(requests(), 1);
  assert.equal(gitWrites(), 1);
  assert.equal(json(scmPulls).length, 1);
  const recovered = await statusAnd(page, 'POST', approved + '/reconcile', 200, () => button(page, 'Check for existing draft').click());
  assert.equal((await recovered.json()).state, 'Published');
  assert.equal(requests(), 1);
  assert.equal(gitWrites(), 1);
  assert.deepEqual(seen, []);
  console.log(JSON.stringify({ staleAndForeignZeroEffects: true, approvedAndRecoveredDrafts: 1, gitWrites: 1 }));
} catch (error) {
  console.error('AT04 checkpoint: ' + step + ' (' + error.name + ')');
  process.exitCode = browser ? 1 : 75;
} finally {
  await browser?.close();
}
