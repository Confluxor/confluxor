// Run under the installed fixture runtime role. Execute the adapter's actual statements against typed rows.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

export async function checkDispatchAuthoritySql(db) {
    const file = readFileSync('src/Orchestrix.Persistence.PostgreSql/PostgreSqlDispatchAuthority.cs', 'utf8');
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
        console.log('PASS scoped dispatch SQL: current membership, tenant isolation, allowance enrollment, exact hold, source projection and identity collision.');
    } finally {
        await db.exec('ROLLBACK');
    }
}
