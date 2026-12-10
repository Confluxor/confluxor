import { createHash } from 'node:crypto';

export async function inspectPersonalEvidence({ signIn, assertStatus, button, expect, assert, workspace, task, recovery }) {
  const { run, job, dispatch, version } = recovery;
  const worker = '/api/v1/workspaces/' + workspace;
  async function evidence(reply, query) {
    assert.deepEqual(Object.fromEntries(new URL(reply.url()).searchParams), query);
    assert.equal(reply.headers()['cache-control'], 'no-store');
    const bytes = await reply.body();
    return [JSON.parse(bytes.toString('utf8')), createHash('sha256').update(bytes).digest('hex')];
  }

  const user = await signIn('owner', 'user', 'runs/' + task + '/' + run);
  const incidentReply = await assertStatus(user.page, 'GET', worker + '/self/incidents', 200,
    () => button(user.page, 'Personal incidents').click());
  const [incident, incidentDigest] = await evidence(incidentReply, { task, run });
  assert.deepEqual([incident.workspace, incident.task, incident.run], [workspace, task, run]);
  assert.equal(incident.rows.length, 1);
  const failures = user.page.getByRole('table', { name:'Attributed verification failures', exact:true });
  await expect(failures).toContainText(run);
  await expect(failures).toContainText(incident.rows[0].evidence);
  assert.deepEqual(user.errors, []);
  await user.context.close();

  const admin = await signIn('owner', 'admin');
  const panel = admin.page.getByRole('region', { name:'Confirmed recovery receipt', exact:true });
  await panel.getByLabel('workspace ID', { exact:true }).fill(workspace);
  await panel.getByLabel('job ID', { exact:true }).fill(job);
  await panel.getByLabel('receipt ID', { exact:true }).fill(dispatch);
  await panel.getByLabel('Expected version', { exact:true }).fill(String(version));
  const receiptReply = await assertStatus(admin.page, 'GET', '/api/v1/platform/recovery/receipts', 200,
    () => button(panel, 'Look up receipt').click());
  const [receipt, receiptDigest] = await evidence(receiptReply, { workspace, job, receipt:dispatch, version:String(version) });
  assert.deepEqual([receipt.workspace, receipt.job, receipt.receipt, receipt.expectedVersion], [workspace, job, dispatch, version]);
  await expect(panel.locator('dd code')).toHaveText(dispatch);
  await expect(panel.locator('dd').filter({ hasText:receipt.state })).toHaveCount(1);
  assert.deepEqual(admin.errors, []);
  await admin.context.close();

  return { incident, receipt, digests:{ incident:incidentDigest, receipt:receiptDigest } };
}
