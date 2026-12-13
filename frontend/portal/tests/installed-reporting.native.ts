import { randomUUID } from 'node:crypto';
import { lstatSync, readFileSync, realpathSync } from 'node:fs';
import { homedir } from 'node:os';
import { dirname, join } from 'node:path';
import { expect, test, type APIRequestContext } from '@playwright/test';

const uuid = /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i;
const digest = /^[a-f0-9]{64}$/i;
const local = '/api/v1/local-identity';

function fixture() {
  const file = process.env.CONFLUXOR_INSTALLED_REPORTING_FIXTURE;
  if (!file || process.platform !== 'darwin' || !process.getuid || process.getuid() === 0)
    throw new Error('An ordinary macOS account and a disposable installed reporting fixture are required.');
  const input = JSON.parse(readFileSync(file, 'utf8'));
  const { profile, port, owner, workspace, run, task, operation, candidate } = input;
  const namedProfiles = join(homedir(), '.confluxor-local-profiles');
  if (typeof profile !== 'string' || dirname(dirname(profile)) !== namedProfiles ||
      !/^v09-[a-z0-9-]+\/profile$/.test(profile.slice(namedProfiles.length + 1)) ||
      realpathSync(profile) !== profile || !Number.isInteger(port) || port < 1024 || port > 65535 ||
      ![owner, workspace, run, task, operation].every(value => typeof value === 'string' && uuid.test(value)) ||
      typeof candidate !== 'string' || !digest.test(candidate))
    throw new Error('The reporting fixture is outside the disposable named-profile contract.');
  const anchor = join(profile, 'management-ca.pem');
  const proof = join(profile, '.confluxor-account-proof');
  if (process.env.NODE_EXTRA_CA_CERTS !== anchor || realpathSync(anchor) !== anchor)
    throw new Error('Use the selected profile CA for this process.');
  const info = lstatSync(proof);
  if (!info.isFile() || info.uid !== process.getuid() || info.nlink !== 1 || (info.mode & 0o777) !== 0o600)
    throw new Error('Invalid local account credential custody.');
  return { origin: 'https://127.0.0.1:' + port, owner: owner.toLowerCase(), workspace: workspace.toLowerCase(),
    run: run.toLowerCase(), task: task.toLowerCase(), operation: operation.toLowerCase(), candidate: candidate.toUpperCase(), proof };
}

async function read(request: APIRequestContext, path: string) {
  const response = await request.get(path, { maxRedirects: 0 });
  expect(response.status()).toBe(200);
  return response.json();
}

test('installed personal portal is served over verified TLS and loopback alone has no authority', async ({ playwright }) => {
  const f = fixture();
  const client = await playwright.request.newContext({ baseURL: f.origin });
  try {
    const portal = await client.get('/console/', { maxRedirects: 0 });
    expect(portal.status()).toBe(200);
    expect(portal.headers()['content-type']).toMatch(/^text\/html/);
    expect(await portal.text()).toMatch(/<div id="root"/);
    expect(await read(client, local)).toEqual({ available: true, account: true });
    const bare = await client.get('/api/v1/workspaces/' + f.workspace + '/runs', { maxRedirects: 0 });
    expect(bare.status()).toBe(401);
    const foreignOrigin = await client.post(local, { maxRedirects: 0,
      headers: { Origin: 'https://outside.invalid',
        'X-Confluxor-Account-Proof': readFileSync(f.proof, 'utf8').trim() }, data: { purpose: 'session' } });
    expect(foreignOrigin.status()).toBe(404);
  } finally {
    await client.dispose();
  }
});

test('installed reporting retains direct lineage, protected review and zero-dollar settlement', async ({ playwright }) => {
  const f = fixture();
  const raw = await playwright.request.newContext({ baseURL: f.origin });
  const session = await raw.post(local, { maxRedirects: 0,
    headers: { 'X-Confluxor-Account-Proof': readFileSync(f.proof, 'utf8').trim() },
    data: { purpose: 'session' } });
  if (session.status() !== 200) {
    await raw.dispose();
    throw new Error('Installed account session returned HTTP ' + session.status());
  }
  const { accessToken } = await session.json();
  const auth = await playwright.request.newContext({ baseURL: f.origin,
    extraHTTPHeaders: { Authorization: 'Bearer ' + accessToken } });
  const root = '/api/v1/workspaces/' + f.workspace;
  const detail = '/backlog/' + f.task + '/runs/' + f.run;
  try {
    expect((await read(auth, '/api/v1/identity')).principalId.toLowerCase()).toBe(f.owner.toLowerCase());
    const run = await read(auth, root + detail);
    expect(run).toMatchObject({ id: f.run, task: f.task, requester: f.owner, mode: 'Build',
      state: 'Completed', reason: 'None', direct: { operation: f.operation } });
    expect(await read(auth, root + '/runs?limit=50')).toContainEqual(run);
    const review = await read(auth, root + '/engineering/intents/' + f.operation + '/candidate');
    expect(review.evidence.run).toBe(f.run);
    expect(review.evidence.diffDigest.toUpperCase()).toBe(f.candidate);
    expect(review.evidence.checks.length).toBeGreaterThan(0);
    expect(review.evidence.checks.every((check: { exitCode: number; outcome: number }) =>
      check.exitCode === 0 && check.outcome === 0)).toBe(true);
    const day = run.enqueuedAt.slice(0, 10);
    const next = new Date(Date.parse(day + 'T00:00:00Z') + 86_400_000).toISOString().slice(0, 10);
    const activity = await read(auth, root + '/activity/self?fromUtc=' + day + 'T00:00:00Z&toUtc=' + next + 'T00:00:00Z');
    expect(activity.providerSettledUsd).toBe(0);
    expect(activity.modes.filter((row: { mode: string | number }) => row.mode === 'Build' || row.mode === 1))
      .toMatchObject([{ distinctRequested: 1, distinctProduced: 1, distinctCompleted: 1,
        confirmedAttempts: 1, unknownAttemptCount: 0, knownOutcomes: 1, failedOutcomes: 0 }]);
    expect(await read(auth, root + '/engineering-features')).toEqual({ workSources: false, telemetry: false });
    for (const suffix of ['/runs', detail]) {
      expect((await auth.get('/api/v1/workspaces/' + randomUUID() + suffix, { maxRedirects: 0 })).status()).toBe(404);
    }
  } finally {
    try {
      expect((await auth.delete(local, { maxRedirects: 0 })).status()).toBe(204);
      expect((await auth.get(root + '/runs', { maxRedirects: 0 })).status()).toBe(401);
    } finally {
      await auth.dispose();
      await raw.dispose();
    }
  }
});
