import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import {randomUUID} from 'node:crypto';

export async function verifyMemberPage(db, sourceUrl, lineage) {
    const source = await readFile(sourceUrl, 'utf8');
    const code = source.split('private static async Task<ImmutableArray<WorkspaceMembership>?> CurrentMembersPageAsync')[1];
    const query = code.match(/"""\s*([\s\S]*?)\s*"""/)[1];
    const workspace = randomUUID(), other = randomUUID(), zero = '00000000-0000-0000-0000-000000000000';
    const principal = n => '00000000-0000-0000-0000-' + n.toString(16).padStart(12, '0');
    const add = (w, p, rev, status) => db.query(
        'INSERT INTO orchestration.workspace_membership_events VALUES($1,$2,$3,0,$4,$5,clock_timestamp())',
        [w, principal(p), rev, status, principal(90)]);
    const page = async (after, size) => (await db.query(query, [workspace, after, size], {rowMode:'array'})).rows;
    const ids = rows => rows.map(row => row[0]);
    let passed = 0;
    const check = (name, value, expected) => {
        assert.deepEqual(value, expected, name);
        console.log('PASS member SQL '+lineage+' '+name);
        passed++;
    };
    await db.exec('BEGIN');
    try {
        check('empty cursor', await page(zero, 100), []);
        await add(other, 1, 1, 1);
        for (const id of [6, 2, 4]) await add(workspace, id, 1, 0);
        for (let i=2; i<=9; i++) await add(workspace, 2, i, i===9 ? 2 : 1);
        check('limit and exact workspace', ids(await page(zero, 2)), [principal(2),principal(4)]);
        check('latest disabled revision', (await page(zero, 1))[0].map(String), [principal(2),'9','0','2']);
        check('exclusive cursor', ids(await page(principal(2), 100)), [principal(4),principal(6)]);
        await add(workspace, 3, 1, 0);
        check('newly inserted principal changes same page', ids(await page(zero, 2)), [principal(2),principal(3)]);
        await add(workspace, 3, 2, 1);
        check('same principal changed since preparation', (await page(principal(2),1))[0].map(String), [principal(3),'2','0','1']);
        check('exhausted page', await page(principal(6),100), []);
    } finally {
        await db.exec('ROLLBACK');
    }
    return passed;
}

export async function verifyHistoryCheckpoint(db, sourceUrl, lineage) {
    const source = await readFile(sourceUrl, 'utf8');
    const code = source.split('private static async Task<HistoryCheckpoint> HistoryCheckpointAsync')[1];
    const query = code.match(/"""\s*([\s\S]*?)\s*"""/)[1];
    const workspace = randomUUID(), owner = randomUUID(), other = randomUUID();
    const read = async () => (await db.query(query, [workspace], {rowMode:'array'})).rows[0].map(Number);
    const append = (id, person, role, actor) => db.query(
        'INSERT INTO orchestration.workspace_membership_events VALUES($1,$2,1,$3,1,$4,clock_timestamp())',
        [id,person,role,actor]);
    const advance = () => db.exec('UPDATE orchestration.scheduler_state SET version=version+1 WHERE singleton');
    const check = (name, actual, expected) => {
        assert.deepEqual(actual,expected,name);
        console.log('PASS membership history '+lineage+' '+name);
    };
    await db.exec('BEGIN');
    try {
        const [revision, count] = await read();
        check('empty scoped history',count,0);
        await append(workspace,owner,1,null); await advance();
        check('initial captured revision and event count',await read(),[revision+1,1]);
        await append(other,randomUUID(),1,null); await advance();
        check('unrelated changes require a new observation without changing the page',await read(),[revision+2,1]);
        await append(workspace,randomUUID(),0,owner); await advance();
        check('later workspace event invalidates prior complete history',await read(),[revision+3,2]);
    } finally { await db.exec('ROLLBACK'); }
}
