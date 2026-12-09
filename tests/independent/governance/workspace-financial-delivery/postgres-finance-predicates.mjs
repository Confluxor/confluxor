import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { pathToFileURL } from 'node:url';

const { PGlite } = await import(pathToFileURL(process.argv[2]));
const migrations = 'src/Orchestrix.Persistence.PostgreSql/Migrations/Sql';
const implementation = await readFile('src/Orchestrix.Persistence.PostgreSql/PostgreSqlWorkspaceFinanceDelivery.cs', 'utf8');
const ledger = implementation.match(/"""\s*(SELECT EXISTS \(\s*SELECT FROM \().+?"""/s)?.[0].slice(3, -3).trim();
const shared = implementation.match(/"""\s*(SELECT bool_and.+?)\s*"""/s)?.[1];
const execution = implementation.match(/"""\s*(SELECT execution_id.+?)\s*"""/s)?.[1];
const exclusive = implementation.match(/"(SELECT pg_advisory_xact_lock.+?)"/)?.[1];
const key = Number(implementation.match(/ActivityExecutionLock = (\d+);/)?.[1]);
assert(ledger && shared && execution && exclusive && key);
const id = (n) => '00000000-0000-4000-8000-' + n.toString().padStart(12, '0');
const workspace = id(1);
const member = id(2);
const actor = id(3);
const neighbor = id(4);
const otherWorkspace = id(5);
const run = id(6);
const absent = id(7);
const task = id(8);
const now = '2026-12-09T00:00:00Z';

for (const name of ['legacy', 'portable']) {
    const pg = await PGlite.create();
    let passed = 0;
    try {
        const version = (await pg.query('show server_version')).rows[0].server_version;
        assert.match(version, /^17\./);
        await pg.exec(`
            CREATE ROLE fixture_owner; CREATE ROLE fixture_runtime;
            CREATE SCHEMA orchestration AUTHORIZATION fixture_owner;
            CREATE SCHEMA observability AUTHORIZATION fixture_owner;
            CREATE SCHEMA accounting AUTHORIZATION fixture_owner;
            GRANT USAGE ON SCHEMA orchestration, observability, accounting TO fixture_runtime;
            SET ROLE fixture_owner;
            SELECT set_config('orchestrix.runtime_role','fixture_runtime',false);
            CREATE TABLE accounting.capacity_accounts(resource_kind smallint NOT NULL CHECK (resource_kind BETWEEN 0 AND 10));
        `);
        const executionDdl = await readFile(migrations + (name === 'legacy' ? '/2__execution_persistence.sql' :
            '/portable.1002__execution_persistence.sql'), 'utf8');
        const creditDdl = await readFile(migrations + (name === 'legacy' ? '/7__member_credits.sql' :
            '/portable.1007__member_credits.sql'), 'utf8');
        if (name === 'legacy') {
            // The embedded catalog fixes current_database() to template1. The native workload applies the complete lineage.
            await pg.exec(executionDdl.slice(executionDdl.indexOf('CREATE TABLE orchestration.projects'), executionDdl.indexOf('DO $privileges$')));
            await pg.exec(creditDdl.slice(0, creditDdl.indexOf('DO $privileges$')));
            await pg.exec(`
                GRANT SELECT, INSERT ON orchestration.tasks, accounting.member_credit_events TO fixture_runtime;
                GRANT SELECT ON orchestration.executions TO fixture_runtime;
                GRANT INSERT (execution_id, task_key, provider_id, mode, created_at) ON orchestration.executions TO fixture_runtime;
                GRANT UPDATE (state, version, finished_at) ON orchestration.executions TO fixture_runtime;
            `);
        } else {
            await pg.exec(executionDdl);
            await pg.exec(creditDdl);
        }
        await pg.exec('SET ROLE fixture_runtime');

        const entry = (workspace, member, actor, op, change, usd) => ({
            Workspace: workspace, Member: member, Actor: actor, Command: {Operation: op, Change: change, Usd: usd, Reason: 'synthetic'}, RecordedAt: now
        });
        const grant = entry(workspace, member, actor, id(9), 0, 25);
        const topUp = entry(workspace, member, actor, id(10), 1, 10);
        const other = entry(workspace, neighbor, actor, id(11), 0, 15);
        const foreign = entry(otherWorkspace, member, actor, id(12), 0, 10);
        for (const [index, e] of [grant, other, foreign, topUp].entries()) {
            await pg.query('INSERT INTO accounting.member_credit_events VALUES ($1,$2::jsonb)', [index + 1, JSON.stringify(e)]);
        }
        const exact = async (expect, target, revision, version, expectedEntry) => {
            const result = (await pg.query(ledger, [workspace, target, revision, version, JSON.stringify(expectedEntry)])).rows[0];
            assert.equal(result.exists, expect);
            ++passed;
        };
        await exact(true, member, 1, 2, grant);
        await exact(true, member, 2, 2, topUp);
        await exact(true, neighbor, 1, 1, other);
        await exact(false, member, 1, 1, grant);
        await exact(false, member, 2, 2, grant);
        await exact(false, member, 1, 2, { ...grant, Actor: neighbor });
        await exact(false, member, 1, 2, { ...grant, Command: { ...grant.Command, Usd: 30 } });
        await exact(false, member, 1, 2, foreign);

        await pg.query('INSERT INTO orchestration.tasks VALUES ($1,null,$2,$3)', [task, 'fixture', now]);
        await pg.query('INSERT INTO orchestration.executions (execution_id,task_key,provider_id,mode,created_at) VALUES ($1,$2,$3,0,$4)', [run, task, 'fixture', now]);
        await pg.exec('BEGIN');
        assert.equal((await pg.query(shared, [[absent], key])).rows[0].bool_and, true);
        ++passed;
        const rows = (await pg.query(execution, [[run, absent]])).rows;
        assert.deepEqual(rows, [{ execution_id: run, version: 1 }]);
        ++passed;
        await pg.exec('ROLLBACK');
        await pg.exec('BEGIN');
        await pg.query(exclusive, [absent, key]);
        assert.equal((await pg.query('SELECT pg_try_advisory_xact_lock_shared(hashtextextended($1::uuid::text,$2)) AS held',
            [absent, key])).rows[0].held, true);
        ++passed;
        await pg.exec('ROLLBACK');
        console.log(`${name} PostgreSQL ${version} financial predicates: ${passed} passed, 0 failed, 0 skipped.`);
    } finally {
        await pg.close();
    }
}
