import { createHash } from 'node:crypto';
import { lstatSync, readFileSync, realpathSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test, type Browser, type Page } from '@playwright/test';

const uuid = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/;
const digest = /^[0-9a-f]{64}$/i;

type Actor = { principal: string; credentialFile: string };
type Run = { run: string; task: string; operation: string; candidate: string; imported: boolean };
type Admission = { project: string; profile: string; profileRevision: number; task: string; taskRevision: string; journal: string };
type Fixture = { management: URL; issuer: URL; workspace: string; actors: Actor[]; runs: Run[]; admission?: Admission };

function privateInput(path: string): Buffer {
  if (!process.getuid || process.getuid() === 0 || !path.startsWith('/private/tmp/confluxor-v09.') ||
      realpathSync(path) !== path) throw new Error('Use a private physical V09 fixture path and ordinary account.');
  const info = lstatSync(path);
  if (!info.isFile() || info.uid !== process.getuid() || info.nlink !== 1 || (info.mode & 0o777) !== 0o600 ||
      info.size < 1 || info.size > 16_384) throw new Error('Fixture input custody could not be verified.');
  return readFileSync(path);
}

function fixture(): Fixture {
  const path = process.env.CONFLUXOR_MANAGED_BROWSER_FIXTURE ?? '';
  const pin = process.env.CONFLUXOR_MANAGED_BROWSER_FIXTURE_SHA256 ?? '';
  const data = privateInput(path);
  if (!digest.test(pin) || createHash('sha256').update(data).digest('hex') !== pin)
    throw new Error('The managed browser fixture pin differs.');
  const value = JSON.parse(data.toString('utf8'));
  const management = new URL(value.management);
  const issuer = new URL(value.issuer);
  for (const uri of [management, issuer])
    if (uri.protocol !== 'https:' || uri.hostname !== '127.0.0.1' || !uri.port ||
        uri.username || uri.password || uri.search || uri.hash) throw new Error('Use exact private HTTPS loopback endpoints.');
  if (management.pathname !== '/' || management.origin === issuer.origin ||
      !/^\/realms\/[A-Za-z0-9_-]+$/.test(issuer.pathname) || !uuid.test(value.workspace) ||
      value.actors?.length !== 2 || value.runs?.length !== 2 ||
      value.actors[0].principal === value.actors[1].principal || value.actors[0].credentialFile === value.actors[1].credentialFile ||
      !value.actors.every((actor: Actor) => uuid.test(actor.principal) && typeof actor.credentialFile === 'string') ||
      !value.runs.every((run: Run) => [run.run,run.task,run.operation].every(id => uuid.test(id)) &&
        digest.test(run.candidate) && typeof run.imported === 'boolean') ||
      value.runs[0].imported === value.runs[1].imported ||
      value.runs[0].run === value.runs[1].run || value.runs[0].operation === value.runs[1].operation)
    throw new Error('Require exact distinct authorized and foreign identities and retained direct/imported runs.');
  return { management, issuer, workspace: value.workspace, actors: value.actors, runs: value.runs, admission: value.admission };
}

async function withIdentity(browser: Browser, f: Fixture, actor: Actor, url: string, use: (page: Page) => Promise<void>) {
  const credentials = JSON.parse(privateInput(actor.credentialFile).toString('utf8'));
  if (typeof credentials.username !== 'string' || typeof credentials.password !== 'string' ||
      !credentials.username || !credentials.password || credentials.username.length > 80 || credentials.password.length > 128)
    throw new Error('Invalid disposable issuer credential fixture.');
  const context = await browser.newContext({ ignoreHTTPSErrors: false, serviceWorkers: 'block' });
  try {
    await context.route('**/*', route => {
      const request = new URL(route.request().url());
      return request.origin === f.management.origin || request.origin === f.issuer.origin ? route.continue() : route.abort();
    });
    const page = await context.newPage();
    const response = await page.goto(new URL(url, f.management).href);
    expect(response?.status()).toBe(200);
    const popupPromise = page.waitForEvent('popup');
    await page.getByRole('button', { name: 'Sign in', exact: true }).click();
    const popup = await popupPromise;
    await popup.waitForURL(candidate => candidate.origin === f.issuer.origin);
    const approval = new URL(popup.url());
    if (approval.origin !== f.issuer.origin ||
        approval.pathname !== f.issuer.pathname + '/protocol/openid-connect/auth' ||
        approval.searchParams.get('redirect_uri') !== f.management.origin + '/console/callback' ||
        approval.searchParams.get('code_challenge_method') !== 'S256' ||
        !/^[\w-]{43}$/.test(approval.searchParams.get('code_challenge') ?? ''))
      throw new Error('Browser sign-in did not use the exact approved issuer and S256 callback.');
    const identity = page.waitForResponse(r => new URL(r.url()).pathname === '/api/v1/identity');
    await popup.locator('input[name=username]').fill(credentials.username);
    await popup.locator('input[name=password]').fill(credentials.password);
    await popup.locator('input[name=password]').press('Enter');
    const bound = await identity;
    expect(bound.status()).toBe(200);
    if ((await bound.json()).principalId !== actor.principal) throw new Error('Browser principal did not match the authorized fixture identity.');
    await use(page);
  } finally {
    await context.close();
  }
}

test('installed managed browser opens both protected direct and imported Build evidence as the requester', async ({ browser }) => {
  const f = fixture();
  const target = (run: Run) => '/console/user/' + f.workspace + '/runs/' + run.task + '/' + run.run;
  await withIdentity(browser, f, f.actors[0]!, '/console/user/' + f.workspace + '/runs', async page => {
    for (const run of f.runs) {
      const url = target(run);
      const review = page.waitForResponse(response => response.request().method() === 'GET' &&
        new URL(response.url()).pathname ===
        '/api/v1/workspaces/' + f.workspace + '/engineering/intents/' + run.operation + '/candidate');
      await page.locator('a[href="' + url + '"]').click();
      await expect(page.getByRole('heading', { name: 'Build run', exact: true })).toBeVisible();
      const result = await review;
      expect(result.status()).toBe(200);
      const record = await result.json();
      expect(record.evidence.run).toBe(run.run);
      expect(record.evidence.diffDigest.toUpperCase()).toBe(run.candidate.toUpperCase());
      expect(record.evidence.checks.length).toBeGreaterThan(0);
      expect(record.evidence.checks.every((check: { exitCode: number }) => check.exitCode === 0)).toBe(true);
      await expect(page.getByRole('region', { name: 'Verified local candidate' })
        .locator('code').filter({ hasText: new RegExp('^' + run.candidate.toUpperCase() + '$') })).toBeVisible();
      await page.getByRole('link', { name: 'Runs', exact: true }).click();
    }
  });
});

test('different genuinely authenticated subject cannot open the foreign managed workspace or get review evidence', async ({ browser }) => {
  const f = fixture();
  const run = f.runs.find(run => run.imported)!;
  const requested = '/console/user/' + f.workspace + '/runs/' + run.task + '/' + run.run;
  await withIdentity(browser, f, f.actors[1]!, requested, async page => {
    await expect(page.getByRole('heading', { name: 'Workspace unavailable', exact: true })).toBeVisible();
    await expect(page.getByRole('heading', { name: 'Verified local candidate', exact: true })).toHaveCount(0);
    await expect(page.getByText(run.candidate.toUpperCase(), { exact: true })).toHaveCount(0);
  });
});

test('installed browser records exact direct and imported intents without queuing a Build', async ({ browser }) => {
  const f = fixture();
  const admission = f.admission;
  if (!admission || ![admission.project, admission.profile, admission.task].every(id => uuid.test(id)) ||
      !Number.isSafeInteger(admission.profileRevision) || admission.profileRevision < 1 ||
      typeof admission.taskRevision !== 'string' || !admission.taskRevision || admission.taskRevision.length > 256)
    throw new Error('Supply an exact disposable project/profile/imported-task admission scope.');
  const journal = admission.journal;
  if (typeof journal !== 'string' || !journal.startsWith('/private/tmp/confluxor-v09.') ||
      realpathSync(journal) !== journal) throw new Error('Use a new physically private admission journal.');
  const custody = lstatSync(journal);
  if (!custody.isDirectory() || custody.uid !== process.getuid?.() || (custody.mode & 0o777) !== 0o700)
    throw new Error('Admission journal custody differs.');
  const receipt = (name: string, value: object) => writeFileSync(join(journal, name), JSON.stringify(value) + '\n',
    { mode: 0o600, flag: 'wx', flush: true });
  receipt('browser-admission-start.json', { workspace: f.workspace, project: admission.project, profile: admission.profile,
    profileRevision: admission.profileRevision, task: admission.task, taskRevision: admission.taskRevision });
  const path = '/api/v1/workspaces/' + f.workspace + '/engineering/intents';
  await withIdentity(browser, f, f.actors[0]!, '/console/user/' + f.workspace + '/projects', async page => {
    const effects: string[] = [];
    await page.route(f.management.origin + path + '**', async route => {
      const request = route.request();
      if (request.method() !== 'POST') return route.fallback();
      const pathname = new URL(request.url()).pathname;
      effects.push(pathname);
      if (pathname !== path) return route.abort();
      const command = request.postDataJSON();
      const matchesTask = effects.length === 1 ?
        command.importedTask === undefined && command.expectedTaskRevision === undefined &&
        command.prompt === 'Use the approved synthetic browser admission fixture.' :
        command.importedTask === admission.task && command.expectedTaskRevision === admission.taskRevision && command.prompt === undefined;
      if (command.project !== admission.project || command.profile !== admission.profile ||
          command.profileRevision !== admission.profileRevision || !uuid.test(command.operation) ||
          command.mode !== 'Build' || effects.length > 2 || !matchesTask) return route.abort();
      receipt('browser-operation-' + effects.length + '.json', {
        operation: command.operation, project: command.project, profile: command.profile,
        profileRevision: command.profileRevision, importedTask: command.importedTask, expectedTaskRevision: command.expectedTaskRevision,
      });
      return route.fallback();
    });
    const minted: string[] = [];
    for (const imported of [false, true]) {
      if (imported) {
        await page.locator('a[href="/console/user/' + f.workspace + '/tasks"]').click();
        await page.locator('a[href="/console/user/' + f.workspace + '/tasks/' + admission.task + '"]').click();
      }
      await page.getByRole('button', { name: imported ? 'Project intent for this task' : 'Project intent from a prompt' }).click();
      if (!imported) await page.getByLabel('Engineering prompt').fill('Use the approved synthetic browser admission fixture.');
      await page.getByLabel('Project', { exact: true }).selectOption(admission.project);
      await page.getByLabel('Code profile revision').selectOption(admission.profile + ':' + admission.profileRevision);
      await page.getByLabel('Intent mode').selectOption('Build');
      await page.getByRole('button', { name: 'Record provisional intent' }).click();
      const acknowledged = page.waitForResponse(response => response.request().method() === 'POST' && new URL(response.url()).pathname === path);
      await page.getByRole('dialog').getByRole('button', { name: 'Confirm' }).click();
      const received = await acknowledged;
      const command = received.request().postDataJSON();
      expect(received.status()).toBe(201);
      expect(command).toMatchObject({ project: admission.project, profile: admission.profile, profileRevision: admission.profileRevision, mode: 'Build' });
      expect(command.operation).toMatch(uuid);
      if (imported) {
        expect(command).toMatchObject({ importedTask: admission.task, expectedTaskRevision: admission.taskRevision });
        expect(command).not.toHaveProperty('prompt');
      } else expect(command).not.toHaveProperty('importedTask');
      const intent = await received.json();
      expect(intent.run).toMatch(uuid);
      expect(intent.state).toBe('AwaitingSourceAndAuthority');
      expect(intent.task).toMatch(uuid);
      if (imported) expect(intent.task).toBe(admission.task);
      else expect(intent.task).not.toBe(admission.task);
      minted.push(intent.run);
      receipt('browser-intent-' + minted.length + '.json', { operation: command.operation, run: intent.run,
        task: intent.task, taskRevision: intent.taskRevision, state: intent.state });
      await expect(page.getByText('Provisional intent recorded. Awaiting source and authority. No jobs were scheduled.')).toBeVisible();
    }
    expect(new Set(minted).size).toBe(2);
    expect(effects).toEqual([path, path]);
  });
});
