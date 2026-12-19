import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

// Verify the adapter's dependency query with the migration-granted runtime permissions.
export async function checkMutationDependencies(db) {
    const code = readFileSync('src/Confluxor.Persistence.PostgreSql/PostgreSqlSchedulingMutations.cs', 'utf8');
    const sql = [...code.matchAll(/"""([\s\S]*?)"""/g)].map(m => m[1].trim());
    const select = sql.find(s => s.startsWith('WITH relevant AS'));
    const outside = sql.find(s => s.startsWith('SELECT account_id,sum'));
    const uuid = n => '04100000-0000-4000-8000-' + String(n).padStart(12, '0');
    const stamp = '2020-01-01T00:00:00Z';
    await db.exec('BEGIN');
    try {
        await db.query('INSERT INTO orchestration.tasks(task_key,task_id,registered_at) VALUES($1,$2,now())', [uuid(1),'scheduling-dependencies']);
        const job = async (n, state, reason, lease, dispatch, reference = 'work') => {
            await db.query(`INSERT INTO orchestration.scheduled_jobs(job_id,task_key,provider_id,work_reference,work_version,
                format_version,funding,resource_bounds,requested_eligible_at,priority,maximum_claims,enqueued_at,eligible_at,
                state,claims,version,terminal_confirmed,reason,governed,lease_owner,lease_token,lease_epoch,lease_expires_at,dispatch_id)
                VALUES($1,$2,'p',$13,'v1',1,4,'[]',$3,1,3,$3,$3,$4,$5,2,$6,$7,false,$8,$9,$10,$11,$12)`,
                [uuid(n),uuid(1),stamp,state,lease?1:0,state===5,reason,lease?'worker':null,lease,lease?1:null,lease?stamp:null,dispatch,reference]);
        };
        await job(2,0,0,null,null);
        await job(3,1,4,null,null);
        await job(4,1,10,null,null);
        await job(5,2,0,uuid(15),null);
        await job(6,5,0,uuid(16),uuid(26));
        await db.query('INSERT INTO accounting.settlement_events VALUES($1,$2,1,true,\'[]\',\'receipt\',now())',[uuid(36),uuid(6)]);
        const ids = async (target, lease, dispatch, evidence, acquire, expire, wake) =>
            (await db.query(select,[target,lease,dispatch,evidence,acquire,expire,wake,stamp,4,null,null])).rows.map(r=>r.job_id);
        // The surrounding SQL suite may leave other active jobs in this disposable database.
        const local = rows => rows.filter(id => id.startsWith('04100000-')).sort();
        assert.deepEqual(local(await ids(uuid(2),null,null,null,true,false,false)), [uuid(2),uuid(5)]);
        assert.deepEqual(local(await ids(uuid(2),null,null,null,false,false,true)), [uuid(2),uuid(3)]);
        assert.deepEqual(local(await ids(null,null,null,null,false,true,true)), [uuid(3),uuid(5)]);
        for (const replay of [[uuid(16),null,null],[null,uuid(26),null],[null,null,uuid(36)]]) {
            assert.deepEqual(local(await ids(uuid(2),...replay,false,false,false)), [uuid(2),uuid(6)]);
        }
        // Admission must carry a selected parent's role history across checkpoints and any
        // earlier fallback claim, including a terminal one. Another family's stages remain outside.
        const registration = sql.find(s => s.startsWith('WITH registration_jobs AS'));
        const family = n => 'v02-stage:' + uuid(n).replaceAll('-','') + ':';
        await job(20,0,0,null,null);
        await job(21,5,0,uuid(121),uuid(221),family(20) + 'a:author:evidence');
        await job(22,0,0,null,null,family(20) + 'b:review:evidence');
        await job(23,0,0,null,null,family(99) + 'c:author:evidence');
        await job(24,5,0,uuid(124),uuid(224));
        await db.query('INSERT INTO orchestration.clarification_events VALUES($1,$2,1,5,$3)',
            [uuid(324),uuid(24),JSON.stringify({Inputs:{FallbackFrom:uuid(20)}})]);
        const register = async (exact, wake, parent, predecessor) => {
            const bounds = n => n == null ? [null,null] : [family(n),family(n).slice(0,-1)+';'];
            return (await db.query(registration,
                [exact,wake,4,...bounds(parent),...bounds(predecessor),predecessor == null ? null : uuid(predecessor)])).rows;
        };
        assert.deepEqual(await register([uuid(50)],false,null,null), []);
        assert.deepEqual(local((await register([uuid(2)],true,null,null)).map(r=>r.job_id)), [uuid(2),uuid(3)]);
        assert.deepEqual(local((await register([uuid(20)],false,20,null)).map(r=>r.job_id)), [uuid(20),uuid(21),uuid(22)]);
        assert.deepEqual(local((await register([uuid(20)],false,null,20)).map(r=>r.job_id)), [uuid(20),uuid(21),uuid(22),uuid(24)]);
        const waiter = family(23) + 'checkpoint:review:receipt';
        await job(25,1,4,null,null,waiter);
        assert.equal((await register([uuid(50)],true,null,null)).find(r=>r.job_id===uuid(25)).work_reference,waiter);
        assert.deepEqual(await register([uuid(50)],false,null,null), []);
        // Account and allowance selection must keep (workspace, member) pairs intact.
        const storage = readFileSync('src/Confluxor.Persistence.PostgreSql/PostgreSqlSchedulingStorage.cs', 'utf8');
        const accountSql = storage.match(/const string accountRows = """([\s\S]*?)""";/)[1] +
            storage.match(/db.Command\(accountRows \+ "( WHERE account_id [^"]+)"/)[1];
        const creditSql = storage.match(/const string creditRows = "([^"]+)"/)[1] + ' ' +
            storage.match(/db.Command\(creditRows \+ """([\s\S]*?)"""/)[1].trim();
        const pairRows = [[80,81],[80,82],[83,81],[83,82]];
        for (const [i,[workspace,member]] of pairRows.entries()) {
            const payload = {Workspace:uuid(workspace), Member:uuid(member)};
            await db.query('INSERT INTO accounting.member_credit_events VALUES($1,$2)', [41000+i,JSON.stringify(payload)]);
            const memberScope = uuid(workspace).replaceAll('-','') + ':' + uuid(member).replaceAll('-','');
            await db.query(`INSERT INTO accounting.capacity_accounts
                (account_id,scope,scope_id,resource_kind,capacity,initial_consumed,consumed,reserved)
                VALUES($1,2,$2,11,20,0,0,0)`,[uuid(90+i),memberScope]);
        }
        const balances = await db.query(creditSql, [[uuid(80),uuid(83)],[uuid(81),uuid(82)]],{rowMode:'array'});
        assert.deepEqual(balances.rows.map(([json])=>Object.values(JSON.parse(json)).sort().join('/')).sort(),
            [[uuid(80),uuid(81)],[uuid(83),uuid(82)]].map(pair=>pair.sort().join('/')).sort());
        const exactAccounts = await db.query(accountSql,[[uuid(91)], [uuid(83).replaceAll('-','')+':'+uuid(82).replaceAll('-','')]]);
        assert.deepEqual(exactAccounts.rows.map(row=>row.account_id).sort(),[uuid(91),uuid(93)]);
        const account = uuid(100);
        await db.query(`INSERT INTO accounting.capacity_accounts
            (account_id,scope,resource_kind,capacity,initial_consumed,consumed,reserved) VALUES($1,0,8,20,0,3,2)`,[account]);
        await db.query('INSERT INTO accounting.resource_reservations VALUES($1,1,$2,2,2,null),($3,1,$2,4,0,3)',[uuid(5),account,uuid(6)]);
        const totals = (await db.query(outside, [[uuid(5)],[account]], {rowMode:'array'})).rows;
        assert.deepEqual(totals.map(([id,held,actual,assumed]) => [id,Number(held),Number(actual),Number(assumed)]),
            [[account,0,3,0]]);
        assert.equal((await db.query('SELECT format_version FROM orchestration.scheduler_state WHERE singleton FOR KEY SHARE')).rows.length,1);
        assert.equal((await db.query('SELECT j.job_id FROM orchestration.scheduled_jobs j WHERE job_id=$1 FOR UPDATE OF j',[uuid(5)])).rows.length,1);
        const filter = sql.find(s => s.startsWith('WHERE account_id=ANY($1)'));
        const capacity = async (n, scope, id, start, end, project = null) =>
            db.query(`INSERT INTO accounting.capacity_accounts
                (account_id,scope,scope_id,task_project_id,resource_kind,capacity,initial_consumed,consumed,reserved,starts_at,ends_at)
                VALUES ($1,$2,$3,$4,8,10,0,0,0,$5,$6)`,[uuid(n),scope,id,project,start,end]);
        await capacity(300,1,'unrelated',null,null);
        await capacity(301,1,'p',null,null);
        await capacity(302,2,'proj',null,null);
        await capacity(303,3,'task',null,null,'foreign');
        await capacity(304,3,'task',null,null,'proj');
        await capacity(305,4,null,'2019-01-01','2019-01-02');
        await capacity(306,4,null,'2020-01-01','2020-01-02');
        await capacity(307,4,null,'2021-01-01','2021-01-02');
        await capacity(308,5,null,'2019-01-01','2019-02-01');
        await capacity(309,5,null,'2019-02-01','2019-03-01');
        const visible = async (held,provider) => (await db.query(
            'SELECT account_id FROM accounting.capacity_accounts ' + filter,
            [held,[],provider,'proj','task',null,stamp])).rows.map(r=>r.account_id)
            .filter(id => id >= uuid(300) && id <= uuid(309)).sort();
        assert.deepEqual(await visible([uuid(300)],'p'), [300,301,302,304,306,308].map(uuid));
        assert.deepEqual(await visible([uuid(300),uuid(309)],null), [300,309].map(uuid));
        console.log('PASS scoped capacity selection, active windows, absent-period witness and historical backing accounts.');
        console.log('PASS admission SQL: exact identities, stage families, capacity waiters, previous fallback and joint member scope.');
    } finally {
        await db.exec('ROLLBACK');
    }
}
