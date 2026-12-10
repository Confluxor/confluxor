// Exercise the production SQL on controlled clock sequences, under the installed runtime role.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

export async function checkOperationalQuerySql(db) {
    const source = readFileSync('src/Orchestrix.Persistence.PostgreSql/PostgreSqlOperationalSnapshot.cs','utf8');
    const queries = [...source.matchAll(/"""\s*([\s\S]*?)\s*"""/g)].map(match => match[1].trim());
    const sql = prefix => {
        const found = queries.filter(query => query.startsWith(prefix));
        assert.equal(found.length, 1);
        return found[0];
    };
    const workspace = '7d01847d-a972-4818-9faa-2eb3543e0001';
    const principal = '7d01847d-a972-4818-9faa-2eb3543e0002';
    const task = '7d01847d-a972-4818-9faa-2eb3543e0003';
    const run = '7d01847d-a972-4818-9faa-2eb3543e0004';
    const stage = '7d01847d-a972-4818-9faa-2eb3543e0005';
    const missing = '7d01847d-a972-4818-9faa-2eb3543e0006';
    const grant = admin => db.query(sql('SELECT member_status='), [workspace,principal,1,admin,1], {rowMode:'array'});
    await db.query('INSERT INTO orchestration.workspace_membership_events VALUES ($1,$2,1,1,1,NULL,now())',[workspace,principal]);
    assert.deepEqual((await grant(true)).rows, [[true]]);
    await db.query('INSERT INTO orchestration.workspace_membership_events VALUES ($1,$2,2,0,1,$2,now())',[workspace,principal]);
    assert.deepEqual((await grant(true)).rows, [[false]]);
    assert.deepEqual((await grant(false)).rows, [[true]]);

    const list = source.match(/OperationalRelations = \[([\s\S]*?)\];/);
    assert.ok(list);
    const tables = [...list[1].matchAll(/"([a-z_]+\.[a-z_]+)"/g)].map(match=>match[1]);
    assert.deepEqual(tables, [
        'accounting.capacity_accounts', 'accounting.global_funding_ceilings',
        'orchestration.scheduled_jobs', 'accounting.resource_reservations',
        'accounting.settlement_events', 'orchestration.clarification_events',
        'orchestration.workspace_membership_events', 'orchestration.work_sources',
        'accounting.member_credit_events', 'orchestration.draft_publication_events',
        'orchestration.draft_publication_intents', 'orchestration.tasks'
    ]);
    const union=tables.map(table=>'SELECT 1 FROM '+table).join(' UNION ALL ');
    const countTemplate=source.match(/db\.ScalarAsync\(\$"(SELECT count\(\*\) FROM [^"]+)"/)[1];
    const sizeTemplate=source.match(/db\.ScalarAsync\(\$"(SELECT coalesce\(sum\(octet_length[^"]+)"/)[1];
    assert.deepEqual((await db.query(countTemplate.replace('{union}',union),[1],{rowMode:'array'})).rows,[[1]]);
    let size=0;
    for (const table of tables) size+=Number((await db.query(sizeTemplate.replace('{table}',table),[],{rowMode:'array'})).rows[0][0]);
    assert.ok(size>1);

    // Seed only this controlled clock, independently of the runtime event projector.
    await db.exec('RESET ROLE');
    await db.query('INSERT INTO observability.operational_streams VALUES($1,20)',[workspace]);
    let sequence=0;
    async function put(job,kind,state,second) {
        await db.query(`INSERT INTO observability.operational_events
          (workspace_id,sequence,schema_version,kind,task_id,run_id,job_id,state,reason,persisted_at,observed_at)
          VALUES($1,$2,1,$3,$4,$5,$6,$7,0,'2026-12-05 00:00:00Z'::timestamptz+$8*interval '1 second',now())`,
          [workspace,++sequence,kind,task,run,job,state,second]);
    }
    await put(run,'job',0,0); await put(run,'clarification',5,0); await put(run,'job',8,2);
    await put(run,'job',0,7); await put(stage,'job',0,7); await put(stage,'clarification',5,7);
    await put(stage,'job',2,8); await put(run,'job',2,8); await put(run,'job',3,9);
    await put(stage,'job',5,11); await put(run,'job',5,12); await put(missing,'job',5,12);await put(run,'job',5,13);
    await db.exec('SET ROLE fixture_runtime');
    const timing=sql('WITH scoped AS MATERIALIZED');
    const rows=(await db.query(timing,[workspace,task,run,5],{rowMode:'array'})).rows;
    assert.equal(rows.length,3);
    const parent=rows.find(row=>row[0]===run);
    assert.equal(new Date(parent[3])-new Date(parent[1]),12000);
    assert.equal(Number(parent[4]),3000);
    assert.equal(Number(parent[5]),5000);
    assert.equal(parent[6],true);
    const child=rows.find(row=>row[0]===stage);
    assert.equal(new Date(child[3])-new Date(child[1]),4000);
    assert.equal(rows.find(row=>row[0]===missing)[1],null);
    assert.equal((await db.query(timing,[task,workspace,run,5])).rows.length,0);
    // Inspect the paired benchmark's independent queue and identity measurements on the same clock.
    const benchmark = readFileSync('benchmarks/observability_runtime.py', 'utf8');
    const measurement = benchmark.match(/sql = f"""(WITH events AS [\s\S]+?)"""/)[1]
        .replaceAll("'{uuid.UUID(case.workspace)}'", "$1").replaceAll("'{safe_run}'", "$2");
    const result = (await db.query(measurement, [workspace, run], {rowMode:'array'})).rows[0][0];
    assert.deepEqual(result.ids, Array.from({length:13}, (_, i) => i+1));
    assert.equal(result.wait, 3000); // Only the parent job's pre-claim queue residence.
    assert.equal((await db.query(measurement,[workspace,missing],{rowMode:'array'})).rows[0][0].wait,null);
    const throughput=sql('WITH terminal AS MATERIALIZED');
    // Stage completion is excluded; the registered parent elapsed covers the whole run.
    const summaries=(await db.query(throughput,[workspace,'2026-12-05','2026-12-06'],{rowMode:'array'})).rows;
    assert.equal(summaries.length,1);
    assert.equal(summaries[0][1],1);
    assert.equal(summaries[0][4],1);
    assert.equal(summaries[0][12],1);
    assert.equal(summaries[0][8],12000);
    assert.equal(summaries[0][10],12000);
    assert.equal((await db.query(throughput,[task,'2026-12-05','2026-12-06'])).rows.length,0);
}
