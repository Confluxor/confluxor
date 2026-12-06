// Run against an existing PGlite ESM installation. The production query text and portable 1005 migration are exercised.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

if (process.argv.length !== 3) throw new Error('Pass the existing PGlite module path.');
const { PGlite } = await import(pathToFileURL(resolve(process.argv[2])));
const db = await PGlite.create();
try {
    const source = readFileSync('src/Orchestrix.Persistence.PostgreSql/PostgreSqlWorkspaceMembership.cs', 'utf8');
    const statements = [...source.matchAll(/"""\s*([\s\S]*?)\s*"""/g)].map(match => match[1].trim());
    const sql = prefix => statements.find(statement => statement.startsWith(prefix));
    await db.exec("CREATE SCHEMA orchestration; CREATE ROLE fixture_runtime; SET orchestrix.runtime_role='fixture_runtime'");
    await db.exec(readFileSync('src/Orchestrix.Persistence.PostgreSql/Migrations/Sql/portable.1005__workspace_membership.sql', 'utf8'));
    await db.exec('GRANT USAGE ON SCHEMA orchestration TO fixture_runtime; SET ROLE fixture_runtime');
    const a = 'aaaaaaaa-aaaa-4aaa-8aaa-000000000001';
    const b = 'bbbbbbbb-bbbb-4bbb-8bbb-000000000001';
    const admin = 'cccccccc-cccc-4ccc-8ccc-000000000001';
    const member = 'dddddddd-dddd-4ddd-8ddd-000000000001';
    const put = (team, actor, revision, role, status, author) =>
        db.query('INSERT INTO orchestration.workspace_membership_events VALUES($1,$2,$3,$4,$5,$6,$7::timestamptz)',
            [team, actor, revision, role, status, author, '2026-12-06T00:00:00Z']);
    await put(a, admin, 1, 1, 1, null);
    await put(b, member, 1, 1, 1, null);
    await put(a, member, 1, 0, 0, admin);
    await put(a, member, 2, 0, 1, member);
    await put(a, member, 3, 0, 2, admin);
    const current = async (team, id) => (await db.query(sql('SELECT revision'), [team, id], {rowMode:'array'})).rows;
    assert.deepEqual(await current(a, member), [[3, 0, 2]]);
    assert.deepEqual(await current(b, member), [[1, 1, 1]]);
    assert.deepEqual(await current(b, admin), []);
    const history = async team => (await db.query(sql('SELECT principal_id'), [team], {rowMode:'array'})).rows;
    assert.deepEqual((await history(a)).map(row => row.slice(0,5)),
        [[admin,1,1,1,null],[member,1,0,0,admin],[member,2,0,1,member],[member,3,0,2,admin]]);
    assert.equal((await history(b)).length, 1);
    console.log('PASS five scoped membership SQL results, including tied timestamps, tenant separation and newest revision.');
} finally {
    await db.close();
}
