import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {test} from 'node:test';
import {pathToFileURL} from 'node:url';

const {PGlite} = await import(pathToFileURL(process.argv[2]));
const text = readFileSync(new URL(
  '../../../src/Confluxor.Persistence.PostgreSql/PostgreSqlInstallationAudit.cs', import.meta.url), 'utf8');
const sql = text.match(/db\.Command\("""\s+([\s\S]*?)\s+"""/)[1];
const installation = '00000000-0000-0000-0000-000000000000';
const deployment = '10000000-0000-0000-0000-000000000001';
const other = '10000000-0000-0000-0000-000000000002';
const db = new PGlite();
try {
  await db.exec(`
    CREATE SCHEMA observability;
    CREATE TABLE observability.operational_events(
      workspace_id uuid, kind text, task_id uuid, run_id uuid, job_id uuid, source_id uuid,
      dispatch_id uuid, sequence bigint, governance jsonb, observed_at timestamptz,
      PRIMARY KEY(workspace_id,sequence));
    INSERT INTO observability.operational_events(workspace_id,kind,sequence,governance,observed_at)
    SELECT '${installation}', 'security-decision', n,
      jsonb_build_object('deployment','${deployment}', 'request',
        '20000000-0000-0000-0000-' || lpad(CASE WHEN n=103 THEN '102' ELSE n::text END, 12, '0'),
        'rule', 9, 'outcome', CASE WHEN n=103 THEN 6 WHEN n=102 THEN 2 ELSE 1 END,
        'actor','redacted', 'reason','redacted', 'policyDigest',repeat('a',64)),
      '2026-12-09T12:00:00Z'::timestamptz
    FROM generate_series(1,103) n;
    INSERT INTO observability.operational_events
    SELECT workspace_id,kind,task_id,run_id,job_id,source_id,dispatch_id,104,
      governance || jsonb_build_object('deployment','${other}'),observed_at
      FROM observability.operational_events WHERE sequence=103;
    INSERT INTO observability.operational_events
    SELECT workspace_id,kind,task_id,run_id,job_id,source_id,dispatch_id,105,
      governance || '{"privilegedEffect":{"restricted":true}}',observed_at
      FROM observability.operational_events WHERE sequence=103;
    INSERT INTO observability.operational_events
    SELECT '${other}',kind,task_id,run_id,job_id,source_id,dispatch_id,106,governance,observed_at
      FROM observability.operational_events WHERE sequence=103;`);
  const page = async before => (await db.query(sql,[installation,deployment,101,before])).rows;

  await test('retains journal order, correlated outcomes and the redacted shape across pages', async () => {
    const first = await page(0);
    assert.deepEqual(first.map(row => Number(row.sequence)), Array.from({length:101}, (_, i) => 103-i));
    assert.equal(first[0].request, first[1].request);
    assert.deepEqual(first.slice(0,2).map(row => row.outcome), [6,2]);
    assert.ok(!JSON.stringify(first).includes('redacted'));
    assert.deepEqual((await page(first[99].sequence)).map(row => Number(row.sequence)), [3,2,1]);
  });
  await test('refuses another installation, workspace or privileged row as a continuation anchor', async () => {
    for (const before of [104,105,106,1000]) assert.deepEqual(await page(before), []);
  });
} finally { await db.close(); }
