import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

export async function checkEngineeringReadSql(db) {
    const source = readFileSync('src/Confluxor.Persistence.PostgreSql/PostgreSqlEngineeringSchedulingReads.cs', 'utf8');
    const queries = [...source.matchAll(/"""([\s\S]*?)"""/g)].map(m => m[1].trim());
    const [prefixSql] = queries.filter(sql => sql.startsWith('SELECT j.job_id,j.work_reference,j.step_key,j.attempt'));
    const [receiptSql] = queries.filter(sql => sql.startsWith('SELECT EXISTS(SELECT 1 FROM accounting.settlement_events') ||
        sql.startsWith('SELECT EXISTS(SELECT FROM accounting.settlement_events'));
    assert(prefixSql && receiptSql, 'Extract the actual bounded stage and terminal receipt reads');
    const id = n => '04120000-0000-4000-8000-' + String(n).padStart(12, '0');
    const key = n => id(n).replaceAll('-', '');
    const prefix = 'v02-stage:' + key(1) + ':' + key(2) + ':review:';
    const exact = 'execution:abcd' + key(3).slice(4);
    const references = [prefix + 'a', prefix.replace('review:', 'review-revision:') + 'b', prefix + 'c'];
    await db.exec('BEGIN');
    try {
        await db.query('INSERT INTO orchestration.tasks(task_key,task_id,registered_at) VALUES($1,$2,now())', [id(1), 'engineering-read-contract']);
        async function insertJob(ref, i) {
            await db.query(`INSERT INTO orchestration.scheduled_jobs(job_id,task_key,provider_id,work_reference,work_version,format_version,
                funding,resource_bounds,requested_eligible_at,priority,maximum_claims,enqueued_at,eligible_at,state,claims,version,
                terminal_confirmed,reason,governed) VALUES($1,$2,'p',$3,'v1',1,4,'[]',now(),0,3,now(),now(),0,0,1,false,0,false)`,
                [id(i + 10),id(1),ref]);
        }
        const queryPrefix = async () => (await db.query(prefixSql,[prefix,prefix.slice(0,-1) + ';'])).rows.map(r=>r.work_reference).sort();
        for (let i = 0; i <= references.length; i++) {
            if (i > 0) await insertJob(references[i-1], i-1);
            assert.deepEqual(await queryPrefix(), references.slice(0,i).filter(r=>r.startsWith(prefix)).sort());
        }
        const local = id(10);
        const receipts = [
            [id(30),id(11),true,'execution:other-job'],
            [id(31),local,false,'execution:unfinished'],
            [id(32),local,true,exact],
            [id(33),local,true,'execution:' + exact.slice(10).toUpperCase()],
            [id(34),local,true,'execution:different'],
            [id(35),local,true,'reconciliation:receipt']
        ];
        for (let i = 0; i <= receipts.length; i++) {
            if (i > 0) {
                const [event,job,terminal,reference] = receipts[i-1];
                await db.query("INSERT INTO accounting.settlement_events VALUES($1,$2,1,$3,'[]',$4,now())",[event,job,terminal,reference]);
            }
            const selected = receipts.slice(0,i).filter(([,job,terminal]) => job===local && terminal).map(r=>r[3]);
            const rows = (await db.query(receiptSql,[local,exact], {rowMode:'array'})).rows;
            assert.deepEqual(rows, [[selected.includes(exact),selected.some(r=>r.startsWith('execution:') && r.toLowerCase()!==exact),selected.at(-1)??null]]);
        }
        console.log('PASS 4 stage-prefix parity and 7 terminal evidence parity cases under runtime permissions');
    } finally {
        await db.exec('ROLLBACK');
    }
}
