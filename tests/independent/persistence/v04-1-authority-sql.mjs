// Run under the installed fixture runtime role. Execute the adapter's actual statements against typed rows.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

export async function checkDispatchAuthoritySql(db) {
    const file = readFileSync('src/Confluxor.Persistence.PostgreSql/PostgreSqlDispatchAuthority.cs', 'utf8');
    const statements = [...file.matchAll(/"""\s*([\s\S]*?)\s*"""/g)].map(match => match[1].trim());
    function sql(prefix) {
        const matches = statements.filter(statement => statement.startsWith(prefix));
        assert.equal(matches.length, 1, prefix);
        return matches[0];
    }

    const workspace = '00000000-5555-4444-8888-000000000001';
    const foreign = '00000000-5555-4444-8888-000000000002';
    const principal = '00000000-5555-4444-8888-000000000003';
    const delegate = '00000000-5555-4444-8888-000000000004';
    const task = '00000000-5555-4444-8888-000000000005';
    const connection = '00000000-5555-4444-8888-000000000006';
    const unrelated = '00000000-5555-4444-8888-000000000007';

    await db.exec('BEGIN');
    try {
        const query = async (prefix, args) => (await db.query(sql(prefix), args, {rowMode: 'array'})).rows;
        const member = 'INSERT INTO orchestration.workspace_membership_events VALUES($1,$2,$3,$4,$5,$6,now())';
        await db.query(member, [workspace, principal, 1, 1, 1, null]);
        await db.query(member, [foreign, principal, 1, 1, 1, null]);
        await db.query(member, [workspace, delegate, 1, 0, 0, principal]);
        await db.query(member, [workspace, delegate, 2, 0, 2, principal]);
        assert.deepEqual(await query('SELECT p.principal_id', [workspace, [delegate,unrelated]]),
            [[delegate, 2, 0, 2]]);
        assert.deepEqual(await query('SELECT p.principal_id', [foreign, [delegate]]), []);

        const grant = {Workspace: workspace, Member: principal, Command: {Change: 0, Operation: unrelated}};
        const change = {Workspace: workspace, Member: principal, Command: {Change: 1, Operation: connection}};
        await db.query('INSERT INTO accounting.member_credit_events VALUES(40101,$1),(40102,$2)',
            [JSON.stringify(grant), JSON.stringify(change)]);
        assert.deepEqual(await query('SELECT EXISTS(SELECT FROM accounting.member_credit_events', [foreign, principal,'0']),
            [[false, null]]);
        assert.deepEqual(await query('SELECT EXISTS(SELECT FROM accounting.member_credit_events', [workspace, delegate,'0']),
            [[true, null]]);
        const [[applies, payload]] = await query('SELECT EXISTS(SELECT FROM accounting.member_credit_events', [workspace, principal,'0']);
        assert.ok(applies);
        assert.deepEqual(JSON.parse(payload), grant);
        assert.deepEqual(await query('SELECT r.reserved_amount', [task, 1, unrelated]), []);

        const issue = {Id: task, Issue: {Assignees: ['owner']}};
        const selected = {Account: 'owner', Principal: delegate};
        const key = {Workspace: workspace, Connection: connection, Container: 'fixture'};
        const state = {Registration: {Key: key, Readers: [delegate]}, Tasks: [issue, {Id: unrelated}],
            Mappings: [selected, {Account: 'unrelated'}], History: [{Account: 'unrelated'}],
            Checkpoint: {Version: 7}, MappingVersion: 2, Enabled: true};
        await db.query('INSERT INTO orchestration.work_sources VALUES($1,$2,$3,$4)',
            [workspace, connection, 'fixture', JSON.stringify(state)]);
        const [[seenWorkspace,seenConnection,container,projected]] = await query('SELECT s.workspace_id', [task]);
        assert.deepEqual([seenWorkspace, seenConnection, container], [workspace, connection, 'fixture']);
        assert.deepEqual(JSON.parse(projected), {...state, Tasks: [issue], Mappings: [selected], History: []});
        assert.deepEqual(await query('SELECT s.workspace_id', [delegate]), []);

        // Different source rows claiming the same task must be returned so the adapter detects the conflict.
        await db.query('INSERT INTO orchestration.work_sources VALUES($1,$2,$3,$4)',
            [foreign, connection, 'fixture', JSON.stringify({...state, Registration: {Key: {...key, Workspace: foreign}}})]);
        assert.equal((await query('SELECT s.workspace_id', [task])).length, 2);
        const read = name => readFileSync('src/Confluxor.Persistence.PostgreSql/' + name + '.cs', 'utf8');
        const literal = (file, key) => {
            const value = file.match(new RegExp('const string ' + key + ' = """([\\s\\S]*?)"""'));
            assert.ok(value, key);
            return value[1].trim();
        };
        const queue = read('PostgreSqlEligibleScheduling');
        const queueOrder = queue.match(/const string QueueOrder = "([^"]+)"/)[1];
        const { rows: [schema] } = await db.query("SELECT to_regclass('orchestration.remote_build_verification') IS NULL AS legacy");
        assert.equal(schema.legacy, true);
        const dueJobs = literal(queue, 'DueJobs');
        assert.equal(dueJobs.split('{0}').length, 2);
        const candidates = async (engineering, cursor) => (await db.query(
            [literal(read('PostgreSqlSchedulingStorage'), 'JobSelect'), dueJobs.replace('{0}', ''),
                engineering ? literal(queue, 'EngineeringParents') : '', queueOrder].join(' '),
            ['2001-01-01T00:00:00Z', ...(cursor || [null,null,null]), 2], {rowMode:'array'})).rows.map(r => r[0]);
        const stamp = '2000-01-01T00:00:00Z';
        await db.query('INSERT INTO orchestration.tasks(task_key,task_id,registered_at) VALUES($1,$2,now())',[task,task]);
        for (const [id,priority,reference] of [[principal,0,'regular'], [delegate,1,'v02-stage:child'], [connection,1,'parent']]) {
            await db.query(`INSERT INTO orchestration.scheduled_jobs(job_id, task_key, provider_id, work_reference, work_version,
                format_version, funding, resource_bounds, requested_eligible_at, priority, maximum_claims, enqueued_at,
                eligible_at, state, claims, version, terminal_confirmed, reason, governed)
                VALUES ($1,$2,'fixture',$3,'v1',1,4,'[]',$4,$5,3,$4,$4,0,0,3,false,0,true)`,
                [id, task, reference, stamp, priority]);
        }
        const enqueueEvent = (id,job,version) => db.query(
            'INSERT INTO orchestration.clarification_events VALUES($1,$2,$3,5,$4::jsonb)',
            [id,job,version, JSON.stringify({Inputs:{EngineeringPolicyDigest:'fixture'}})]);
        await enqueueEvent(connection, connection, 1);
        await enqueueEvent(delegate, delegate, 1);
        assert.deepEqual(await candidates(false), [delegate, connection]);
        assert.deepEqual(await candidates(false, [1,stamp,connection]), [principal]);
        assert.deepEqual(await candidates(true), [connection]);

        const checkpointSource = read('PostgreSqlSchedulingReads');
        const base = [...checkpointSource.matchAll(/"""\s*(SELECT event_id,[^"]*?WHERE job_id=\$1)\s*"""\s*\+ predicate/g)][0][1].trim();
        const [,registeredClause,previousClause,latestClause] = checkpointSource.match(/predicate = registered \? "([^"]+)"\s*:\s*previous \? "([^"]+)"\s*:\s*"([^"]+)"/);
        const checkpoints = async (job,clause) => (await db.query(base + clause,[job],{rowMode:'array'})).rows;
        assert.deepEqual(await checkpoints(principal,registeredClause), []);
        await enqueueEvent(unrelated, connection, 2);
        assert.deepEqual((await checkpoints(connection, registeredClause)).map(r => r[0]), [connection, unrelated]);
        assert.deepEqual((await checkpoints(connection, latestClause)).map(r => r[0]), [unrelated]);
        assert.deepEqual((await checkpoints(connection, previousClause)).map(r => r[0]), [connection]);
        console.log('PASS bounded queue SQL: ordered keyset pagination, engineering roots and missing/duplicate registration visibility.');
        console.log('PASS scoped dispatch SQL: current membership, tenant isolation, allowance enrollment, exact hold, source projection and identity collision.');
    } finally {
        await db.exec('ROLLBACK');
    }
}
