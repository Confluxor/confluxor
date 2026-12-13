// Exercise the production projection and whole-page bound on PostgreSQL 17 via an operator-supplied PGlite module.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';

const { PGlite } = await import(pathToFileURL(process.argv[2]));
const source = file => readFileSync(new URL('../../../src/Confluxor.Persistence.PostgreSql/' + file, import.meta.url), 'utf8');
const sql = source('PostgreSqlPersonalProviderEvidence.cs').match(/db\.Command\("""\s+([\s\S]*?)\s+"""/)[1];
const registrationSql = source('PostgreSqlOperationalDisclosure.cs').match(/db\.ScalarAsync\("""\s+(SELECT NOT EXISTS\(SELECT FROM unnest[\s\S]+?)\s+"""/)[1];
const db = new PGlite();
const id = n => '10000000-0000-0000-0000-' + String(n).padStart(12, '0');
const [workspace, task, run, actor, taskKey] = [1, 2, 3, 4, 5].map(id);
const prefix = 'v02-stage:' + run.replaceAll('-', '');
const revision = 'exact-source-revision';
const digest = 'a'.repeat(64);
const args = [run, prefix + ':', prefix + ';', workspace, task, actor, workspace, revision, 7, '14', '1', task, '^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$'];
let checks = 0;
const pass = message => { checks++; console.log('PASS ' + message); };
const read = async (scope = args) => (await db.query(sql, scope)).rows;
try {
  const version = (await db.query('SHOW server_version_num')).rows[0].server_version_num;
  assert.equal(Math.floor(Number(version) / 10000), 17);
  await db.exec(`CREATE SCHEMA orchestration; CREATE SCHEMA observability;
    CREATE TABLE orchestration.scheduled_jobs(job_id uuid PRIMARY KEY, dispatch_id uuid UNIQUE, task_key uuid,
      provider_id text COLLATE "C", lease_epoch bigint, governed boolean, work_reference text COLLATE "C" NOT NULL);
    CREATE TABLE orchestration.clarification_events(event_id uuid PRIMARY KEY, job_id uuid, job_version bigint,
      event_kind smallint, payload jsonb, UNIQUE (job_id,job_version));
    CREATE TABLE orchestration.executions(execution_id uuid PRIMARY KEY, task_key uuid, provider_id text COLLATE "C");
    CREATE TABLE observability.execution_completions(execution_id uuid PRIMARY KEY, evidence jsonb);
    CREATE TABLE observability.operational_events(workspace_id uuid, task_id uuid, run_id uuid, job_id uuid,
      dispatch_id uuid, lease_epoch bigint, source_id uuid, source_version bigint, governance jsonb,
      observed_at timestamptz, kind text, state integer, schema_version smallint, sequence bigserial, trace_id text);`);
  await db.exec(source('../Orchestrix.Persistence.PostgreSql/Migrations/Sql/14__stage_reference_index.sql'));
  await db.exec(source('../Orchestrix.Persistence.PostgreSql/Migrations/Sql/28__personal_governance_seek.sql'));
  assert.deepEqual((await read()).map(row => [row.job_id, row.exhausted]), [[null, false]]);
  pass('No retained attributable dispatch yields an empty page.');

  function checkpoint(inputs = {}, context = {}) {
    return { Inputs: {
      Authority: { Requester: actor, Scope: { Workspace: workspace, Task: task, Revision: revision } },
      MembershipRevision: 3,
      EngineeringPolicyDigest: digest,
      ContextReceipt: { Version: 1, QualifiedRuntimeVersion: digest, PolicyDigest: digest,
        Model: 'fixture-model', ModelRevision: 'fixture-v1', Recipient: 'never-return-recipient',
        Sources: [{ SourceId: '/private/source.txt' }], ...context },
      ...inputs,
    } };
  }
  async function job(n, flags = {}) {
    await db.query('INSERT INTO orchestration.scheduled_jobs VALUES($1,$2,$3,$4,$5,$6,$7)',
      [id(n), id(n + 1000), taskKey, flags.provider ?? 'fixture-provider', 2, flags.governed ?? true,
        flags.reference ?? (id(n) === run ? 'parent' : prefix + ':stage' + n)]);
  }
  async function evidence(n, { columns = {}, inputs = {}, context = {}, governance = {}, root = false } = {}) {
    const event = id(n + 2000);
    if (root)
      await db.query('INSERT INTO orchestration.clarification_events VALUES($1,$2,1,5,$3)', [id(n + 3000), id(n), checkpoint()]);
    await db.query('INSERT INTO orchestration.clarification_events VALUES($1,$2,7,7,$3)',
      [event, id(n), checkpoint(inputs, context)]);
    await operationalEvent(n, governance, columns);
  }
  async function operationalEvent(n, governance = {}, columns = {}) {
    const event = id(n + 2000);
    await db.query(`INSERT INTO observability.operational_events(workspace_id,task_id,run_id,job_id,dispatch_id,lease_epoch,
      source_id,source_version,governance,observed_at,kind,state,schema_version,trace_id)
      VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,now(),$10,$11,$12,'trace-must-not-escape')`, [
      columns.workspace ?? workspace, columns.task ?? task, columns.run ?? run, columns.job ?? id(n), columns.dispatch ?? id(n + 1000),
      columns.epoch ?? 2, columns.source ?? event, columns.sourceVersion ?? 7,
      { version: 1, actor, request: event, rule: 14, outcome: 1, policyDigest: digest, ...governance },
      columns.kind ?? 'dispatch-input', columns.state ?? 7, columns.schema ?? 1,
    ]);
  }
  async function execution(n, { provider = 'fixture-provider', task = taskKey, status = 0 } = {}) {
    const dispatch = id(n + 1000);
    await db.query('INSERT INTO orchestration.executions VALUES($1,$2,$3)', [dispatch, task, provider]);
    await db.query('INSERT INTO observability.execution_completions VALUES($1,$2)',
      [dispatch, { ProviderStatus: status, providerTrace: 'not-projected' }]);
  }

  await job(3); await evidence(3, { root: true }); await execution(3);
  await job(6); await evidence(6, { governance: { recipient: actor, workspace } });
  await job(7); await evidence(7, { context: { QualifiedRuntimeVersion: null } }); await execution(7);
  await job(8); await evidence(8, { context: { PolicyDigest: 'b'.repeat(64) } }); await execution(8);
  await job(9); await evidence(9); await execution(9, { provider: 'other-provider' });
  await job(10); await evidence(10); await execution(10, { task: id(90) });
  await job(36); await evidence(36, { context: { Model: 'models/private' } }); await execution(36);
  await job(37, { provider: 'C:private' }); await evidence(37); await execution(37, { provider: 'C:private' });
  await job(38); await evidence(38, { context: { ModelRevision: 'revision\nremote' } }); await execution(38);
  const values = (await read()).map(row => [row.job_id, row.provider_id, row.provider_status, row.model, row.model_revision, row.exhausted]);
  assert.deepEqual(values, [
    [id(3), 'fixture-provider', '0', 'fixture-model', 'fixture-v1', false],
    [id(6), null, null, null, null, false],
    [id(7), 'fixture-provider', '0', null, null, false],
    [id(8), 'fixture-provider', '0', null, null, false],
    [id(9), null, null, null, null, false],
    [id(10), null, null, null, null, false],
    [id(36), 'fixture-provider', '0', null, null, false],
    [id(37), null, '0', null, null, false],
    [id(38), 'fixture-provider', '0', null, null, false],
  ]);
  assert.ok(!JSON.stringify(await read()).includes('must-not-escape'));
  pass('An exact checkpoint supplies qualified model evidence and a matching execution supplies provider evidence.');
  pass('Unqualified context, missing execution and substituted execution do not supply verified facts.');
  pass('Path-bearing and multiline labels remain unknown even when the durable execution matches.');

  const registration = async (overrides = {}) => (await db.query(registrationSql,
    [[overrides.run ?? run], [overrides.task ?? task], [overrides.revision ?? revision], 5,
      overrides.actor ?? actor, overrides.workspace ?? workspace])).rows[0]['?column?'];
  assert.equal(await registration(), true);
  for (const key of ['run', 'task', 'revision', 'actor', 'workspace']) assert.equal(await registration({ [key]: id(90) }), false);
  pass('The existing production registration query rejects a substituted workspace, task, run, revision or requester.');

  for (const [n, variation] of [
    [11, { governance: { actor: id(90) } }], [12, { governance: { recipient: id(90) } }],
    [13, { governance: { workspace: id(90) } }], [14, { governance: { deployment: id(90) } }],
    [15, { governance: { privilegedEffect: {} } }], [16, { governance: { rule: 1 } }],
    [17, { governance: { outcome: 2 } }], [18, { governance: { version: 2 } }],
    [19, { columns: { workspace: id(90) } }], [20, { columns: { task: id(90) } }],
    [21, { columns: { run: id(90) } }], [22, { columns: { job: id(90) } }],
    [23, { columns: { dispatch: id(90) } }], [24, { columns: { epoch: 1 } }],
    [25, { columns: { source: id(90) } }], [26, { columns: { sourceVersion: 8 } }],
    [27, { columns: { kind: 'settlement' } }], [28, { columns: { state: 5 } }],
    [29, { columns: { schema: 2 } }], [30, { governance: { request: id(90) } }],
    [31, { inputs: { Authority: { ...checkpoint().Inputs.Authority, Requester: id(90) } } }],
    [32, { inputs: { MembershipRevision: null } }], [33, { inputs: { EngineeringPolicyDigest: null } }],
  ]) {
    await job(n); await evidence(n, variation);
    assert.ok(!(await read()).some(row => row.job_id === id(n)), 'Incorrectly allowed variant ' + n);
    checks++;
  }
  console.log('PASS 23 mismatched tenant, requester, revision evidence or effect-attribution cases.');
  await job(34, { governed: false }); await evidence(34);
  await job(35, { reference: 'other-run' }); await evidence(35);
  assert.deepEqual((await read()).map(row => row.job_id), [3, 6, 7, 8, 9, 10, 36, 37, 38].map(id));
  pass('Ungoverned and unrelated jobs cannot enter the bounded run projection.');

  await operationalEvent(3, { recipient: id(90), outcome: 2 });
  assert.deepEqual((await read()).map(row => row.job_id), [6, 7, 8, 9, 10, 36, 37, 38].map(id));
  await db.query('DELETE FROM observability.operational_events WHERE source_id=$1', [id(2006)]);
  assert.deepEqual((await read()).map(row => row.job_id), [7, 8, 9, 10, 36, 37, 38].map(id));
  pass('A later incompatible evidence head and expiry invalidate the prior snapshot.');

  await db.exec(`INSERT INTO orchestration.scheduled_jobs
    SELECT md5(i::text)::uuid,NULL,NULL,'unrelated',NULL,true,'other:'||i FROM generate_series(1,10000) i;
    INSERT INTO observability.operational_events(workspace_id,task_id,run_id,governance)
    SELECT md5(i::text)::uuid,md5(i::text)::uuid,md5(i::text)::uuid,jsonb_build_object('request',md5(i::text)::uuid)
    FROM generate_series(1,10000) i;
    ANALYZE orchestration.scheduled_jobs; ANALYZE observability.operational_events;`);
  const plan = (await db.query('EXPLAIN (ANALYZE,BUFFERS,FORMAT JSON) ' + sql, args)).rows[0]['QUERY PLAN'][0].Plan;
  const nodes = function*(node) { yield node; for (const child of node.Plans ?? []) yield* nodes(child); };
  const scans = [...nodes(plan)].filter(node => ['scheduled_jobs', 'operational_events'].includes(node['Relation Name']));
  assert.ok(scans.some(node => node['Index Name'] === 'scheduled_jobs_work_reference'));
  assert.ok(scans.some(node => node['Index Name'] === 'personal_governance_request_head'));
  assert.ok(scans.every(node => node['Node Type'] !== 'Seq Scan' && node['Actual Rows'] <= 65));
  pass('Both scoped seeks use indexes with 10,000 unrelated jobs and events.');

  for (let n = 39; n <= 74; n++) await job(n);
  assert.ok((await read()).every(row => row.exhausted === true));
  pass('More than 64 candidate stages signals whole-page saturation.');
  console.log(`Personal provider evidence PostgreSQL ${version}: ${checks} passed, 0 failed, 0 skipped.`);
} finally {
  await db.close();
}
