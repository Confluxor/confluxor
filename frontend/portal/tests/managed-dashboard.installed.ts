import { createHash } from 'node:crypto';
import { lstatSync, readFileSync, realpathSync } from 'node:fs';
import { expect, test, type Browser, type Page, type Response } from '@playwright/test';

const uuid = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/;
const digest = /^[0-9a-f]{64}$/i;
type Run = { run: string; task: string };
type Fixture = {
  management: URL;
  issuer: URL;
  workspace: string;
  actor: { principal: string; credentialFile: string };
  runs: Run[];
};

function privateInput(path: string): Buffer {
  const uid = process.getuid?.();
  if (!uid || !path.startsWith('/private/tmp/confluxor-v09.') || realpathSync(path) !== path)
    throw new Error('Use the ordinary account and an exact private installed fixture.');
  const custody = lstatSync(path);
  if (!custody.isFile() || custody.uid !== uid || custody.nlink !== 1 || (custody.mode & 0o777) !== 0o600 ||
      custody.size < 1 || custody.size > 16_384) throw new Error('Unverified private fixture custody.');
  return readFileSync(path);
}

function loopback(value: string): URL {
  const uri = new URL(value);
  if (uri.hostname !== '127.0.0.1' || uri.protocol !== 'https:' || !uri.port ||
      uri.username || uri.password || uri.search || uri.hash) throw new Error('Unverified fixture HTTPS origin.');
  return uri;
}

function fixture(): Fixture {
  const json = privateInput(process.env.CONFLUXOR_MANAGED_BROWSER_FIXTURE ?? '');
  const pin = process.env.CONFLUXOR_MANAGED_BROWSER_FIXTURE_SHA256 ?? '';
  if (!digest.test(pin) || createHash('sha256').update(json).digest('hex') !== pin)
    throw new Error('Managed fixture digest differs.');
  const data = JSON.parse(json.toString('utf8'));
  const management = loopback(data.management);
  const issuer = loopback(data.issuer);
  if (management.origin === issuer.origin || management.pathname !== '/' ||
      !/^\/realms\/[A-Za-z0-9_-]+$/.test(issuer.pathname) || !uuid.test(data.workspace) ||
      data.actors?.length !== 2 || !uuid.test(data.actors[0].principal) ||
      typeof data.actors[0].credentialFile !== 'string' || data.runs?.length !== 2 ||
      !data.runs.every((run: Run) => uuid.test(run.task) && uuid.test(run.run)))
    throw new Error('Expected a bounded managed workspace and exact reviewed fixtures.');
  return { management, issuer, workspace: data.workspace, actor: data.actors[0], runs: data.runs };
}

async function withDashboard(browser: Browser, f: Fixture, area: 'overview' | 'usage',
  evidencePath: string, use: (page: Page, evidence: Response) => Promise<void>) {
  const auth = JSON.parse(privateInput(f.actor.credentialFile).toString('utf8'));
  if (typeof auth.username !== 'string' || typeof auth.password !== 'string' ||
      auth.username.length < 1 || auth.username.length > 80 || auth.password.length < 1 || auth.password.length > 128)
    throw new Error('Invalid disposable identity fixture.');
  const context = await browser.newContext({ ignoreHTTPSErrors: false, serviceWorkers: 'block' });
  try {
    await context.route('**/*', route => {
      const address = new URL(route.request().url());
      return [f.management.origin, f.issuer.origin].includes(address.origin) ? route.continue() : route.abort();
    });
    const page = await context.newPage();
    const initial = await page.goto(new URL('/console/user/' + f.workspace + '/' + area, f.management).href);
    expect(initial?.status()).toBe(200);
    const authorization = await test.step('Activate the enabled full-page sign-in by keyboard', async () => {
      const button = page.getByRole('button', { name: 'Sign in', exact: true });
      await expect(button).toBeEnabled();
      const opened = page.waitForURL(address => address.searchParams.get('response_type') === 'code');
      await button.press('Enter');
      await opened;
      return page.url();
    });
    const authUrl = new URL(authorization);
    expect(authUrl.origin).toBe(f.issuer.origin);
    expect(authUrl.pathname).toBe(f.issuer.pathname + '/protocol/openid-connect/auth');
    expect(authUrl.searchParams.get('redirect_uri')).toBe(f.management.origin + '/console/callback');
    expect(authUrl.searchParams.get('code_challenge_method')).toBe('S256');
    expect(authUrl.searchParams.get('code_challenge')).toMatch(/^[A-Za-z0-9_-]{43}$/);
    const received = (path: string) => page.waitForResponse(response =>
      response.request().method() === 'GET' && new URL(response.url()).origin === f.management.origin &&
      new URL(response.url()).pathname === path && response.status() === 200);
    const bound = received('/api/v1/identity');
    const evidence = received(evidencePath);
    await page.locator('input[name=username]').fill(auth.username);
    await page.locator('input[name=password]').fill(auth.password);
    await page.locator('input[name=password]').press('Enter');
    const [identity, response] = await Promise.all([bound, evidence]);
    if ((await identity.json()).principalId !== f.actor.principal) throw new Error('Unexpected dashboard principal.');
    await use(page, response);
  } finally {
    await context.close();
  }
}

test('installed engineering overview matches actual API and keyboard opens its exact run', async ({ browser }) => {
  const f = fixture();
  const prefix = '/api/v1/workspaces/' + f.workspace;
  await withDashboard(browser, f, 'overview', prefix + '/runs', async (page, response) => {
    const runs: { id: string; task: string; mode: string }[] = await response.json();
    expect(runs.length).toBeGreaterThan(0);
    await expect(page.getByRole('heading', { name: 'Engineering overview', exact: true })).toBeVisible();
    const tile = page.locator('.metric').filter({ has: page.getByText('Recent runs', { exact: true }) });
    await expect(tile.locator('strong')).toHaveText(String(runs.length));
    const target = runs.slice(0, 5).find(run => f.runs.some(item => item.run === run.id && item.task === run.task));
    if (!target) throw new Error('The active overview omitted both pinned reviewed runs.');
    const detail = '/console/user/' + f.workspace + '/runs/' + target.task + '/' + target.id;
    await page.locator('a[href="' + detail + '"]').press('Enter');
    await expect(page).toHaveURL(new URL(detail, f.management).href);
    await expect(page.getByRole('heading', { name: target.mode + ' run', exact: true })).toBeVisible();
    await expect(page.getByRole('region', { name: 'Current execution', exact: true })).toBeVisible();
  });
});

test('installed usage renders actual mode totals with telemetry disabled', async ({ browser }) => {
  const f = fixture();
  const activity = '/api/v1/workspaces/' + f.workspace + '/activity/self';
  await withDashboard(browser, f, 'usage', activity, async (page, response) => {
    const report: { modes: { mode: number; distinctRequested: number; distinctProduced: number; distinctCompleted: number; clarifiedRequests: number }[] }
      = await response.json();
    expect(report.modes.some(mode => mode.mode === 1 && mode.distinctCompleted > 0)).toBe(true);
    await expect(page.getByRole('heading', { name: 'Usage and credits', exact: true })).toBeVisible();
    await expect(page.getByText('Operational telemetry is disabled for this installation.', { exact: true })).toBeVisible();
    const table = page.getByRole('table', { name: 'Task outcomes by execution mode' });
    for (const mode of report.modes) {
      const name = ['Analyze', 'Build', 'Assist'][mode.mode];
      if (!name) throw new Error('The activity API returned an unsupported execution mode.');
      const row = table.getByRole('row').filter({ has: page.getByRole('cell', { name, exact: true }) });
      await expect(row.getByRole('cell')).toHaveText([
        name, String(mode.distinctRequested), String(mode.distinctProduced),
        String(mode.distinctCompleted), String(mode.clarifiedRequests),
      ]);
    }
  });
});
