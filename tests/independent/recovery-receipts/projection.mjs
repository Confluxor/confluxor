// Exercise the production terminal-recovery query with the existing portable PostgreSQL test package.
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { pathToFileURL } from 'node:url';

const { PGlite } = await import(pathToFileURL(process.argv[2]));
const source = await readFile(new URL('../../../src/Orchestrix.Persistence.PostgreSql/PostgreSqlRecoveryReceipt.cs', import.meta.url), 'utf8');
const sql = source.match(/db\.Command\("""\s+([\s\S]*?)\s+"""/)[1];
const db = new PGlite();
const id = number => '10000000-0000-0000-0000-' + String(number).padStart(12, '0');
const [workspace, other, job, dispatch] = [1, 2, 3, 4].map(id);
const state = 5;
const timestamp = '2026-01-01T00:00:00.000Z';
const reference = 'resolution:' + dispatch.replaceAll('-', '') + ':20:';
const projected = async ([targetJob, terminal, prefix, scope] = [job, dispatch, reference, workspace]) =>
  (await db.query(sql, [targetJob, terminal, prefix, 1, [scope]])).rows;

try {
  await db.exec(`CREATE SCHEMA orchestration; CREATE SCHEMA accounting;
    CREATE TABLE orchestration.scheduled_jobs(job_id uuid PRIMARY KEY, dispatch_id uuid, state smallint, governed boolean);
    CREATE TABLE orchestration.clarification_events(job_id uuid, event_kind smallint, payload jsonb);
    CREATE TABLE accounting.settlement_events(event_id uuid PRIMARY KEY,job_id uuid,terminal_confirmed boolean,
      evidence_reference text,recorded_at timestamptz);
    CREATE ROLE fixture_runtime; GRANT USAGE ON SCHEMA orchestration, accounting TO fixture_runtime;
    GRANT SELECT ON ALL TABLES IN SCHEMA orchestration, accounting TO fixture_runtime;`);
  await db.query('INSERT INTO orchestration.scheduled_jobs VALUES($1,$2,$3,true)', [job, dispatch, state]);
  await db.query('INSERT INTO orchestration.clarification_events VALUES($1,1,$2)', [job, {
    Inputs: { MembershipRevision: 5, Authority: { Scope: { Workspace: workspace } } },
  }]);
  await db.exec('SET ROLE fixture_runtime');
  assert.deepEqual(await projected(), []);
  console.log('PASS unrecorded receipt has no terminal projection');
  await db.exec('RESET ROLE');
  await db.query('INSERT INTO accounting.settlement_events VALUES($1,$2,true,$3,$4)',
    [dispatch, job, reference + id(5).replaceAll('-', ''), timestamp]);
  await db.exec('SET ROLE fixture_runtime');
  assert.deepEqual(await projected(), [{state, recorded_at: new Date(timestamp)}]);
  console.log('PASS exact terminal settlement and database event time are returned');
  for (const key of [[job, dispatch, reference, other], [job, id(8), reference, workspace], [id(8), dispatch, reference, workspace],
    [job, dispatch, reference.replace(':20:', ':21:'), workspace]])
    assert.deepEqual(await projected(key), []);
  console.log('PASS foreign workspace, job, dispatch and stale ledger version disclose nothing');
  await db.exec('RESET ROLE; UPDATE accounting.settlement_events SET terminal_confirmed=false; SET ROLE fixture_runtime');
  assert.deepEqual(await projected(), []);
  console.log('PASS uncertain evidence cannot become a confirmed recovery receipt');
} finally { await db.close(); }
