import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { request } from 'node:https';
import { expect } from '@playwright/test';

const route = /\/api\/v1\/platform\/observability\/(quality|drift)$/;
const views = ['quality', 'drift'];
const panelName = view => 'Installation cohort ' + view;

function produce(material, action) {
  return new Promise((resolve, reject) => {
    // The test driver owns this loopback producer. Browser requests go unchanged to the published Worker.
    const connection = request(material.control, {
      method: 'POST', ca: readFileSync(material.ca), timeout: 15_000,
      headers: { authorization: 'Bearer ' + material.key, 'content-length': '1' },
    }, response => {
      response.resume();
      response.once('end', () => response.statusCode === 204 ? resolve() : reject(new Error('Operations fixture producer refused')));
    });
    connection.on('timeout', () => connection.destroy(new Error('Operations fixture producer expired')));
    connection.on('error', reject);
    connection.end(action);
  });
}

export async function observeOperationsEvaluation(page, origin, material, describe) {
  const digests = [];
  for (const [action, required] of [['1', 'current'], ['2', 'awaiting-evaluation']]) {
    let verified = false;
    for (let attempt = 0; attempt < 3; attempt++) {
      let production;
      const hold = async intercepted => {
        production ??= produce(material, action);
        try { await production; }
        catch { return intercepted.abort(); }
        return intercepted.continue();
      };
      describe('receive published quality and drift for ' + required);
      await page.route(route, hold);
      let replies;
      try {
        const received = views.map(view => page.waitForResponse(response =>
          response.url() === origin + '/api/v1/platform/observability/' + view &&
          response.request().method() === 'GET', { timeout: 22_000 }));
        replies = await Promise.all([...received, page.evaluate(() => window.dispatchEvent(new Event('focus')))]);
      } finally {
        await page.unroute(route, hold);
      }
      await production;
      const statuses = replies.slice(0, views.length).map(reply => reply.status());
      describe('verify ' + required + ' quality and drift HTTP statuses ' + statuses.join('/'));
      if (statuses.some(status => status === 403)) {
        assert.ok(statuses.every(status => status === 403 || status === 200));
        continue;
      }
      const captured = await Promise.all(views.map(async (view, index) => {
        const response = replies[index];
        assert.equal(response.status(), 200, 'Expected the published ' + view + ' response');
        assert.equal(response.headers()['cache-control'], 'no-store');
        const bytes = await response.body();
        const data = JSON.parse(bytes);
        return { bytes, data };
      }));
      const coverageState = value => ['enrolled', 'current', 'awaiting-evaluation', 'stale', 'insufficient-evidence', 'withheld']
        .includes(value) ? value : 'unexpected';
      for (const [index, { data }] of captured.entries()) {
        const view = views[index];
        describe('verify published ' + view + ' scope and series for ' + required + ' (' + coverageState(data.coverage) + ')');
        assert.deepEqual([data.version, data.scope, data.view, data.coverage], [1, 'installation-purpose', view, 'enrolled']);
        assert.equal(data.series.length, 1);
      }
      describe('observe ' + required + ' in quality and drift (retained coverage ' +
        captured.map(({ data }) => coverageState(data.series[0].coverage)).join('/') + ')');
      if (captured.some(({ data }) => data.series[0].coverage !== required)) continue;
      for (const [index, { bytes, data }] of captured.entries()) {
        const view = views[index];
        const point = data.series[0];
        describe('verify exact ' + required + ' metric, value, classification and samples for published ' + view);
        const row = page.getByRole('region', { name: panelName(view), exact: true })
          .getByRole('table', { name: 'Enrolled operations cohort' }).getByRole('row').filter({ hasText: 'VerificationPassRate' });
        const cells = row.getByRole('cell');
        const value = required === 'current' && view === 'quality' ? 0.8 : null;
        const classification = required === 'current' && view === 'drift' ? 'ConfirmedDrift' : null;
        const samples = required === 'current' ? 5 : null;
        assert.deepEqual([point.metric, point.value, point.classification, point.samples],
          ['VerificationPassRate', value, classification, samples]);
        describe('verify ' + required + ' rendering for published ' + view);
        await expect(cells.nth(1)).toHaveText(required);
        await expect(cells.nth(2)).toHaveText(String(value ?? classification ?? 'Unavailable'));
        await expect(cells.nth(3)).toHaveText(String(samples ?? 'Unavailable'));
        describe('verify ' + required + ' evaluation timestamp for published ' + view);
        if (required === 'current') assert.ok(Number.isFinite(Date.parse(point.evaluatedAtUtc)));
        else assert.equal(point.evaluatedAtUtc, null);
        digests.push(createHash('sha256').update(bytes).digest('hex'));
      }
      verified = true;
      break;
    }
    assert.ok(verified, 'The installed page did not observe the required retained coverage');
  }
  return digests;
}

export async function expectOperationsEvaluationWithdrawn(page) {
  await expect(page.getByRole('heading', { name: 'Choose a workspace', exact: true })).toBeVisible();
  for (const view of views) {
    await expect(page.getByRole('region', { name: panelName(view), exact: true })).toHaveCount(0);
  }
}
