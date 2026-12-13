import { createHash } from 'node:crypto';
import { lstatSync, readFileSync, realpathSync } from 'node:fs';
import { expect, test, type Browser, type Page } from '@playwright/test';

const uuid = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/;
const digest = /^[0-9a-f]{64}$/i;

type Actor = { principal: string; credentialFile: string };
type Run = { run: string; task: string; operation: string; candidate: string; imported: boolean };
type Fixture = { management: URL; issuer: URL; workspace: string; actors: Actor[]; runs: Run[] };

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
  return { management, issuer, workspace: value.workspace, actors: value.actors, runs: value.runs };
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
      const review = page.waitForResponse(response => new URL(response.url()).pathname ===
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
      await expect(page.getByText(run.candidate.toUpperCase(), { exact: true }).first()).toBeVisible();
      await page.getByRole('link', { name: 'Runs', exact: true }).click();
    }
  });
});

test('different genuinely authenticated subject cannot open the foreign managed workspace or get review evidence', async ({ browser }) => {
  const f = fixture();
  const run = f.runs[0]!;
  const requested = '/console/user/' + f.workspace + '/runs/' + run.task + '/' + run.run;
  await withIdentity(browser, f, f.actors[1]!, requested, async page => {
    await expect(page.getByRole('heading', { name: 'Workspace unavailable', exact: true })).toBeVisible();
    await expect(page.getByRole('heading', { name: 'Verified local candidate', exact: true })).toHaveCount(0);
    await expect(page.getByText(run.candidate.toUpperCase(), { exact: true })).toHaveCount(0);
  });
});
