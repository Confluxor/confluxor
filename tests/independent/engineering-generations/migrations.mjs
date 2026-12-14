import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { readFile } from 'node:fs/promises';
import { pathToFileURL } from 'node:url';
const {PGlite} = await import(pathToFileURL(process.argv[2]));
const root = new URL('../../../src/Confluxor.Persistence.PostgreSql/', import.meta.url);
const storage = await readFile(new URL('PostgreSqlEngineeringGeneration.cs', root), 'utf8');
const insert = storage.match(/RequireOneAsync\(db, """\s*(INSERT INTO orchestration\.engineering_generation[\s\S]+?)\s*"""/)[1];

for (const id of ['24', 'portable.1024']) {
    let db = await new PGlite();
    let count = 0;
    const check = (value, expected) => { assert.deepEqual(value, expected); count++; };
    const denied = async (fn, code) => { await assert.rejects(fn, e => e.code === code); count++; };
    try {
        const ddl = await readFile(new URL('../Orchestrix.Persistence.PostgreSql/Migrations/Sql/' + id + '__engineering_generation.sql', root), 'utf8');
        await db.exec('CREATE ROLE fixture_runtime; CREATE SCHEMA orchestration; GRANT USAGE ON SCHEMA orchestration TO fixture_runtime');
        await db.transaction(async tx => {
            await tx.query("SELECT set_config('orchestrix.runtime_role','fixture_runtime',true)");
            await tx.exec(ddl);
        });
        await db.exec('SET ROLE fixture_runtime');
        const dep = randomUUID(), actor = randomUUID(), first = randomUUID(), second = randomUUID();
        const row = [dep, 1, randomUUID(), actor, 1, 0, 'a'.repeat(64), first, 'b'.repeat(64)];
        const versions = async () => (await db.query('SELECT version::int, generation_id, action FROM orchestration.engineering_generation WHERE deployment_id=$1 ORDER BY version', [dep], {rowMode:'array'})).rows;
        check(await versions(), []);
        await assert.rejects(db.transaction(async tx => { await tx.query(insert, row); throw Error('interrupted'); }), /interrupted/);
        check(await versions(), []);
        await db.query(insert, row);
        await denied(() => db.query(insert, [dep, 2, ...row.slice(2)]), '23505');
        await denied(() => db.query(insert, [dep, 1, randomUUID(), ...row.slice(3)]), '23505');
        await denied(() => db.query(insert, [dep,2,randomUUID(),actor,2,2,row[6],first,row[8]]), '23514');
        await denied(() => db.query(insert, [dep,2,randomUUID(),actor,2,1,row[6],first,'invalid']), '23514');
        await db.query(insert,[dep,2,randomUUID(),actor,2,1,row[6],first,row[8]]);
        await db.query(insert,[dep,3,randomUUID(),actor,3,0,row[6],second,'c'.repeat(64)]);
        await denied(() => db.exec('UPDATE orchestration.engineering_generation SET action=3'), '42501');
        await denied(() => db.exec('DELETE FROM orchestration.engineering_generation'), '42501');
        check(await versions(),[[1,first,1],[2,first,2],[3,second,3]]);
        const image = await db.dumpDataDir();
        await db.close();
        db = await new PGlite({loadDataDir:image});
        await db.exec('SET ROLE fixture_runtime');
        check(await versions(),[[1,first,1],[2,first,2],[3,second,3]]);
        console.log(id + ' engineering generation persisted SQL checks: ' + count + ' passed.');
    } finally { await db.close(); }
}
