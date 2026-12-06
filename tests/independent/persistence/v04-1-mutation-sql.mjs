import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

// Verify the adapter's dependency query with the migration-granted runtime permissions.
export async function checkMutationDependencies(db) {
    const code = readFileSync('src/Orchestrix.Persistence.PostgreSql/PostgreSqlSchedulingMutations.cs', 'utf8');
    const sql = [...code.matchAll(/"""([\s\S]*?)"""/g)].map(m => m[1].trim());
    const select = sql.find(s => s.startsWith('WITH relevant AS'));
    const outside = sql.find(s => s.startsWith('SELECT account_id,sum'));
    const uuid = n => '04100000-0000-4000-8000-' + String(n).padStart(12, '0');
    const stamp = '2020-01-01T00:00:00Z';
    await db.exec('BEGIN');
    try {
        await db.query('INSERT INTO orchestration.tasks(task_key,task_id,registered_at) VALUES($1,$2,now())', [uuid(1),'scheduling-dependencies']);
        const job = async (n, state, reason, lease, dispatch) => {
            await db.query(`INSERT INTO orchestration.scheduled_jobs(job_id,task_key,provider_id,work_reference,work_version,
                format_version,funding,resource_bounds,requested_eligible_at,priority,maximum_claims,enqueued_at,eligible_at,
                state,claims,version,terminal_confirmed,reason,governed,lease_owner,lease_token,lease_epoch,lease_expires_at,dispatch_id)
                VALUES($1,$2,'p','work','v1',1,4,'[]',$3,1,3,$3,$3,$4,$5,2,$6,$7,false,$8,$9,$10,$11,$12)`,
                [uuid(n),uuid(1),stamp,state,lease?1:0,state===5,reason,lease?'worker':null,lease,lease?1:null,lease?stamp:null,dispatch]);
        };
        await job(2,0,0,null,null);
        await job(3,1,4,null,null);
        await job(4,1,10,null,null);
        await job(5,2,0,uuid(15),null);
        await job(6,5,0,uuid(16),uuid(26));
        await db.query('INSERT INTO accounting.settlement_events VALUES($1,$2,1,true,\'[]\',\'receipt\',now())',[uuid(36),uuid(6)]);
        const ids = async (target, lease, dispatch, evidence, acquire, expire, wake) =>
            (await db.query(select,[target,lease,dispatch,evidence,acquire,expire,wake,stamp,4])).rows.map(r=>r.job_id);
        // The surrounding SQL suite may leave other active jobs in this disposable database.
        const local = rows => rows.filter(id => id.startsWith('04100000-')).sort();
        assert.deepEqual(local(await ids(uuid(2),null,null,null,true,false,false)), [uuid(2),uuid(5)]);
        assert.deepEqual(local(await ids(uuid(2),null,null,null,false,false,true)), [uuid(2),uuid(3)]);
        assert.deepEqual(local(await ids(null,null,null,null,false,true,true)), [uuid(3),uuid(5)]);
        for (const replay of [[uuid(16),null,null],[null,uuid(26),null],[null,null,uuid(36)]]) {
            assert.deepEqual(local(await ids(uuid(2),...replay,false,false,false)), [uuid(2),uuid(6)]);
        }
        const account = uuid(100);
        await db.query(`INSERT INTO accounting.capacity_accounts
            (account_id,scope,resource_kind,capacity,initial_consumed,consumed,reserved) VALUES($1,0,8,20,0,3,2)`,[account]);
        await db.query('INSERT INTO accounting.resource_reservations VALUES($1,1,$2,2,2,null),($3,1,$2,4,0,3)',[uuid(5),account,uuid(6)]);
        const totals = (await db.query(outside, [[uuid(5)],[account]], {rowMode:'array'})).rows;
        assert.deepEqual(totals.map(([id,held,actual]) => [id,Number(held),Number(actual)]),[[account,0,3]]);
        assert.equal((await db.query('SELECT format_version FROM orchestration.scheduler_state WHERE singleton FOR KEY SHARE')).rows.length,1);
        assert.equal((await db.query('SELECT j.job_id FROM orchestration.scheduled_jobs j WHERE job_id=$1 FOR UPDATE OF j',[uuid(5)])).rows.length,1);
    } finally {
        await db.exec('ROLLBACK');
    }
}
