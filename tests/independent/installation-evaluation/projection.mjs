import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';
const { PGlite } = await import(pathToFileURL(process.argv[2]));
const repository = new URL('../../../src/Confluxor.Persistence.PostgreSql/', import.meta.url);
const read = path => readFileSync(new URL(path, repository), 'utf8');
const projection = read('PostgreSqlInstallationEvaluation.cs').match(/db.Command\(\$"""([\s\S]+?)"""/)[1];
const workspace = '10000000-0000-4000-8000-000000000001';
const tenant = '10000000-0000-4000-8000-000000000002';
const rule = '10000000-0000-4000-8000-000000000003';
const actor = '10000000-0000-4000-8000-000000000004';
for (const portable of [false, true]) {
  let db = new PGlite();
  try {
    const database = portable ? 'template1' : 'engineering_orchestrator_test';
    await db.exec('CREATE ROLE orchestrator_test_owner; CREATE ROLE orchestrator_test;');
    if (!portable) {
      await db.exec('CREATE DATABASE engineering_orchestrator_test OWNER orchestrator_test_owner;');
      const data = await db.dumpDataDir();
      await db.close();
      db = new PGlite({ loadDataDir: data, database });
    } else await db.exec('ALTER DATABASE template1 OWNER TO orchestrator_test_owner');
    await db.exec(`SET ROLE orchestrator_test_owner; CREATE SCHEMA observability;
      GRANT USAGE ON SCHEMA observability TO orchestrator_test;
      BEGIN; SELECT set_config('orchestrix.runtime_role','orchestrator_test',true);
      ${read('../Orchestrix.Persistence.PostgreSql/Migrations/Sql/' + (portable ? 'portable.1012__operational_incidents.sql' : '12__operational_incidents.sql'))}
      COMMIT; RESET ROLE; SET ROLE orchestrator_test; SET search_path=pg_catalog,pg_temp;`);
    const readRow = (version, fence) => db.query(projection.replace('{lockRow}', fence ? 'FOR KEY SHARE OF a' : ''),
      [workspace, rule, version]).then(result => result.rows);
    const write = scope => db.query('INSERT INTO observability.incident_policies VALUES ($1,$2,1,$3,clock_timestamp(),\'{}\')', [scope, rule, actor]);
    const evaluate = (scope, value) => db.query(`INSERT INTO observability.incidents VALUES ($1,$2,1,1,clock_timestamp(),null,
      'Acknowledged',1,$3,5,'PossibleDrift')`, [scope, rule, value]);
    await write(tenant);
    await evaluate(tenant, 0.1);
    assert.deepEqual(await readRow(1, false), []);
    await write(workspace);
    assert.equal((await readRow(1, false))[0].policy_version, null);
    await evaluate(workspace, 0.8);
    let [row] = await readRow(1, false);
    assert.deepEqual([row.observed_value, row.drift_state, row.samples, row.recorded_at], ['0.8', 'PossibleDrift', 5, null]);
    await db.query(`INSERT INTO observability.incident_transitions(workspace_id,rule_id,revision,policy_version,recorded_at,transition,severity,next_delivery_at)
      VALUES ($1,$2,1,1,clock_timestamp(),'Acknowledged',1,clock_timestamp())`, [workspace, rule]);
    [row] = await readRow(1, true);
    assert.ok(row.recorded_at >= row.evaluated_at);
    await db.query('INSERT INTO observability.incident_policies VALUES ($1,$2,2,$3,clock_timestamp(),\'{}\')', [workspace, rule, actor]);
    assert.deepEqual(await readRow(1, true), []);
    assert.equal((await readRow(2, true))[0].policy_version, 1);
    console.log(`PASS ${database}: stock query isolates the enrolled workspace, rejects superseded policy and fences acknowledgement evidence`);
  } finally { await db.close(); }
}
