// Run the production indexed projection against directly attributed fictional events.
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { pathToFileURL } from 'node:url';

const { PGlite } = await import(pathToFileURL(process.argv[2]));
const source = await readFile(new URL('../../../src/Orchestrix.Persistence.PostgreSql/PostgreSqlPersonalIncidents.cs', import.meta.url), 'utf8');
const sql = source.match(/db\.Command\("""\s+([\s\S]*?)\s+"""/)[1];
const db = new PGlite();
const id = number => '10000000-0000-0000-0000-' + String(number).padStart(12, '0');
const [workspace, task, run, actor] = [1, 2, 3, 4].map(id);
const timestamp = '2026-01-01T00:00:00.000Z';
const artifact = 'a'.repeat(64);
const policy = 'b'.repeat(64);
const revision = 'fixture-revision';
const args = [workspace, task, run, actor, workspace, '18', '6', 1, task, revision];

async function record(number, changes = {}) {
  const job = id(number + 100);
  const receipt = id(number + 1000);
  const governance = { version: 1, workspace, recipient: actor, rule: 18, outcome: 6,
    request: receipt, artifactDigest: artifact, policyDigest: policy, ...changes.governance };
  await db.query('INSERT INTO observability.operational_events VALUES($1,$2,$3,$4,$5,$6,$7,1,$8,$9,DEFAULT)', [
    changes.workspace ?? workspace, task, changes.run ?? run, job, receipt, timestamp,
    changes.kind ?? 'verification', changes.state ?? 0, changes.noAttribution ? null : governance,
  ]);
  await db.query('INSERT INTO accounting.settlement_events VALUES($1,$2,$3,$4,$5)',
    [changes.receipt ?? receipt, job, changes.terminal ?? true, 'v02-verification-failed:' + artifact, timestamp]);
  await db.query('INSERT INTO orchestration.clarification_events VALUES($1,1,$2)', [job, {
    Inputs: { MembershipRevision: 1, EngineeringPolicyDigest: policy, Authority: {
      Requester: changes.requester ?? actor, Scope: { Workspace: workspace, Task: task, Revision: changes.revision ?? revision },
    } },
  }]);
  return receipt;
}

try {
  await db.exec(`CREATE SCHEMA orchestration; CREATE SCHEMA accounting; CREATE SCHEMA observability;
    CREATE TABLE observability.operational_events(workspace_id uuid,task_id uuid,run_id uuid,job_id uuid,source_id uuid,
      observed_at timestamptz,kind text,schema_version int,state integer,governance jsonb,sequence bigserial);
    CREATE INDEX operational_events_run ON observability.operational_events(workspace_id,task_id,run_id,sequence);
    CREATE TABLE orchestration.clarification_events(job_id uuid,event_kind smallint,payload jsonb);
    CREATE TABLE accounting.settlement_events(event_id uuid PRIMARY KEY,job_id uuid,terminal_confirmed boolean,
      evidence_reference text,recorded_at timestamptz);
    CREATE ROLE fixture_runtime; GRANT USAGE ON SCHEMA orchestration, accounting, observability TO fixture_runtime;
    GRANT SELECT ON ALL TABLES IN SCHEMA orchestration, accounting, observability TO fixture_runtime;`);
  const exact = await record(1);
  for (const [index, changes] of [
    { governance: { recipient: id(80) } }, { governance: { actor: id(81) } }, { governance: { deployment: id(82) } },
    { governance: { workspace: id(83) } }, { governance: { request: id(84) } }, { governance: { policyDigest: artifact } },
    { noAttribution: true }, { workspace: id(85) }, { run: id(86) }, { kind: 'incident' }, { state: 1 },
    { terminal: false }, { receipt: id(87) }, { requester: id(88) }, { revision: 'past-revision' },
  ].entries()) await record(index + 2, changes);
  await db.exec('SET ROLE fixture_runtime');
  const initial = (await db.query(sql, args)).rows;
  assert.deepEqual(initial.map(row => row.source_id), [exact]);
  assert.equal(initial[0].exhausted, false);
  console.log('PASS only an exact attributed failed verification with current registration and terminal settlement is projected');
  assert.equal((await db.query(sql, args.map((item, index) => index === 3 ? id(89) : item))).rows[0].source_id, null);
  console.log('PASS another recipient cannot see the attributed receipt');
  await db.exec(`RESET ROLE; INSERT INTO observability.operational_events(workspace_id,task_id,run_id,kind)
    SELECT '${workspace}','${task}','${run}','noise' FROM generate_series(1,300); SET ROLE fixture_runtime;`);
  const bounded = (await db.query(sql, args)).rows;
  assert.equal(bounded[0].source_id, null);
  assert.equal(bounded[0].exhausted, true);
  console.log('PASS old evidence beyond the run scan reports suppressed coverage');
} finally { await db.close(); }
