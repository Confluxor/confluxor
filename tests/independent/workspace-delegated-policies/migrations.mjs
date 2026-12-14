import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { readFile } from 'node:fs/promises';
import { pathToFileURL } from 'node:url';
const { PGlite } = await import(pathToFileURL(process.argv[2]));
const root = new URL('../../../src/Confluxor.Persistence.PostgreSql/Migrations/', import.meta.url);
const boundary = await readFile(new URL('PortableBoundarySql.cs', root), 'utf8');
const policy = await readFile(new URL('../PostgreSqlWorkspaceGovernanceDelegations.cs', root), 'utf8');
const projection = policy.match(/SELECT revision, transition, severity, recorded_at[\s\S]*?LIMIT 25/)[0];
const uuid = () => randomUUID();
const digest = 'a'.repeat(64);

for (const [legacy, current] of [['29', '33'], ['portable.1029', 'portable.1033']]) {
  const db = new PGlite();
  let count = 0;
  const check = (a, b) => { assert.deepEqual(a, b); count++; };
  const deny = async (fn, code) => { await assert.rejects(fn, x => x.code === code); count++; };
  try {
    await db.exec('CREATE ROLE fixture_runtime; CREATE SCHEMA orchestration; CREATE SCHEMA observability; GRANT USAGE ON SCHEMA orchestration TO fixture_runtime;');
    for (const name of [legacy + '__workspace_provider_policy', current + '__workspace_delegated_policies']) {
      await db.transaction(async tx => {
        await tx.query("SELECT set_config('orchestrix.runtime_role','fixture_runtime',true)");
        await tx.exec(await readFile(new URL('../../Orchestrix.Persistence.PostgreSql/Migrations/Sql/' + name + '.sql', root), 'utf8'));
      });
    }
    for (const name of ['workspace_routing_policy_limits','workspace_governance_delegations']) {
      const predicate = boundary.match(new RegExp("AND \\(to_regclass\\('orchestration\\." + name +
        "'\\) IS NULL OR \\([\\s\\S]*?\\n           \\)\\)"))[0];
      check((await db.query('SELECT true ' + predicate + ' AS verified')).rows[0].verified, true);
    }
    const workspace = uuid(), neighbor = uuid(), actor = uuid(), principal = uuid(), rule = uuid(), unrelated = uuid();
    await db.exec('SET ROLE fixture_runtime');
    await db.query(`INSERT INTO orchestration.workspace_provider_policy_events VALUES($1,1,$2,$3,$4,$5,$5,ARRAY['installed'],now())`,
      [workspace, uuid(), actor, uuid(), digest]);
    const limit = 'INSERT INTO orchestration.workspace_routing_policy_limits VALUES($1,$2,$3,$4,$5,$6)';
    await deny(() => db.query(limit, [workspace,2,[digest],0,true,['Local']]), '23503');
    await deny(() => db.query(limit, [workspace,1,[digest],2,true,['Local']]), '23514');
    await deny(() => db.query(limit, [workspace,1,[digest],0,true,['Local','Subscription','MeteredMonetary','PrepaidMonetaryCredit','Unknown']]), '23514');
    await db.query(limit, [workspace,1,[digest],0,true,['Local']]);
    check((await db.query('SELECT model_refs, maximum_fallbacks, funding_classes FROM orchestration.workspace_routing_policy_limits')).rows,
      [{model_refs:[digest],maximum_fallbacks:0,funding_classes:['Local']}]);
    await deny(() => db.exec('UPDATE orchestration.workspace_routing_policy_limits SET maximum_fallbacks=1'), '42501');
    await deny(() => db.exec('DELETE FROM orchestration.workspace_routing_policy_limits'), '42501');
    const grant = 'INSERT INTO orchestration.workspace_governance_delegations VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15)';
    const args = [uuid(),workspace,principal,rule,1,digest,actor,1,uuid(),uuid(),1,3,true,'2030-01-01Z',digest];
    await deny(() => db.query(grant, args.map((value,index) => index===13 ? null : value)), '23514');
    await db.query(grant,args);
    await deny(() => db.query(grant,args.map((value,index) => index===3 ? unrelated : value)), '23505');
    await deny(() => db.exec('UPDATE orchestration.workspace_governance_delegations SET active=false'), '42501');
    await db.exec(`RESET ROLE;
      CREATE TABLE observability.incident_transitions (workspace_id uuid, rule_id uuid, policy_version int, revision bigint,
        transition text, severity int, recorded_at timestamptz, delivery_attempts int);
      GRANT USAGE ON SCHEMA observability TO fixture_runtime;
      GRANT SELECT ON observability.incident_transitions TO fixture_runtime;
      GRANT UPDATE (delivery_attempts) ON observability.incident_transitions TO fixture_runtime;`);
    const add = (w,r,v,n,t) => db.query('INSERT INTO observability.incident_transitions VALUES($1,$2,$3,$4,$5,2,clock_timestamp())',[w,r,v,n,t]);
    await add(workspace,rule,1,1,'Opened');
    await add(neighbor,rule,1,2,'Remote workspace');
    await add(workspace,unrelated,1,3,'Other rule');
    await add(workspace,rule,2,4,'Replaced rule');
    await db.exec('SET ROLE fixture_runtime');
    check((await db.query(projection + ' FOR SHARE',[workspace,rule,1])).rows.map(x=>x.transition), ['Opened']);
    console.log(current + ' delegated policy SQL checks: ' + count + ' passed.');
  } finally { await db.close(); }
}
