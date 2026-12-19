import { bindSchemaConstants } from './migration-inventory.mjs';
// PostgreSQL 17 PGlite catalog tests. The registered Npgsql test separately covers actual pooled logins.
import assert from 'node:assert/strict';
import { readFileSync, readdirSync } from 'node:fs';
import { resolve } from 'node:path';
import { test } from 'node:test';
import { pathToFileURL } from 'node:url';

const { PGlite } = await import(pathToFileURL(resolve(process.argv[2])));
const sqlDirectory = 'src/Orchestrix.Persistence.PostgreSql/Migrations/Sql';
const directory = 'src/Confluxor.Persistence.PostgreSql/Migrations/';
function literal(file, label) {
    const source = readFileSync(directory + file + '.cs', 'utf8');
    const start = source.indexOf(label);
    assert(start >= 0, label);
    return source.slice(start).match(/"""\s*([\s\S]*?)\s*"""/)[1];
}
const schemaMarker = 'orchestrix:portable-v1:migration-metadata';
const tableMarker = 'orchestrix:portable-v1:schema-migrations';
const schema = bindSchemaConstants(literal('PortableBoundarySql', 'static string Schema')
    .replaceAll('{{MigrationHistorySql.PortableMarker}}', schemaMarker)
    .replaceAll('{{MigrationHistorySql.PortableTableMarker}}', tableMarker),
    readFileSync("src/Confluxor.Persistence.PostgreSql/Migrations/PortableBoundarySql.cs", "utf8"),
    readFileSync("src/Confluxor.Core/PersonalBuildLimits.cs", "utf8"));
const session = literal('PortableBoundarySql', 'const string Session');
const bootstrap = literal('MigrationHistorySql', 'const string BootstrapSchema') + schemaMarker
    + literal('MigrationHistorySql', 'const string BootstrapTable') + tableMarker + "';";
const owner = 'fixture_owner', runtime = 'fixture_runtime', migrator = 'fixture_migrator';
const identity = ['template1', owner, migrator, runtime, 'other_database', 'postgres', 10];
const stages = readdirSync(sqlDirectory).filter(n => n.startsWith('portable.')).sort();
assert.equal(stages.length, 51);
assert.deepEqual(stages.slice(-16), ['portable.1036__project_execution.sql', 'portable.1037__project_profiles.sql', 'portable.1038__engineering_run_intents.sql', 'portable.1039__engineering_source_baselines.sql', 'portable.1040__remote_build_verification.sql', 'portable.1041__subscription_input_limits.sql', 'portable.1042__subscription_sender_authority.sql', 'portable.1043__subscription_sender_engineering_scope.sql', 'portable.1044__subscription_sender_checkpoint_scalars.sql', 'portable.1045__metered_sender_authority.sql', 'portable.1046__subscription_sender_author_recovery.sql', 'portable.1047__subscription_sender_recovery_continuity.sql', 'portable.1048__subscription_sender_execution_budget.sql', 'portable.1049__stored_subscription_input_limits.sql', 'portable.1050__subscription_sender_checkpoint_flag.sql', 'portable.1051__engineering_task_execution.sql']);
const historicalStages = stages.filter(file => file < "portable.1039__");

await test('portable runtime catalog compatibility and isolation', async t => {
    const db = new PGlite();
    const scalar = async (sql, args) => (await db.query(sql, args, {rowMode:'array'})).rows[0]?.[0] === true;
    try {
        await db.exec(`
            CREATE ROLE fixture_owner NOLOGIN NOINHERIT;
            CREATE ROLE fixture_runtime LOGIN NOINHERIT CONNECTION LIMIT 10;
            CREATE ROLE fixture_migrator LOGIN NOINHERIT CONNECTION LIMIT 3;
            GRANT fixture_owner TO fixture_migrator WITH ADMIN FALSE, INHERIT FALSE, SET TRUE;
            ALTER DATABASE template1 IS_TEMPLATE false;
            ALTER DATABASE template1 OWNER TO fixture_owner;
            SET ROLE fixture_owner;
            REVOKE ALL ON DATABASE template1 FROM PUBLIC;
            GRANT CONNECT ON DATABASE template1 TO fixture_runtime, fixture_migrator;
            REVOKE ALL ON SCHEMA public FROM PUBLIC;
            SET search_path=pg_catalog,pg_temp;
            SET orchestrix.runtime_role='fixture_runtime'`);
        await db.exec(bootstrap);
        // Use the frozen pre-V05 runtime stage groups (scheduling includes clarification and membership).
        const bounds = [1,2,3,3,3,6,6,8,9,10,11,12];
        const runtimeArgs = stage => [owner,runtime,true,true,true,...bounds.slice(2).map(i => stage >= i),
            null,null,stage >= 15 ? true : null,stage >= 16,stage >= 17,stage >= 18,stage >= 19];
        for (const [index,file] of historicalStages.entries()) {
            await db.exec('SET ROLE fixture_owner');
            await db.exec(readFileSync(sqlDirectory + '/' + file, 'utf8'));
            // Standalone PGlite restricts pg_subscription to its fixture login. The SQL tests
            // ownership and effective grants for the independently bound runtime role.
            await db.exec('RESET ROLE');
            const stage = index + 1;
            await t.test('runtime at ' + (1000 + stage), async () => {
                assert.equal(await scalar(schema, runtimeArgs(stage)), ![1,3,4,6].includes(stage));
            });
            if (stage === 14) {
                await t.test('fully reverted 1014 catalog requires trusted history to distinguish it from 1013', async () => {
                    await db.exec('BEGIN; DROP INDEX orchestration.scheduled_jobs_work_reference, orchestration.clarification_fallback_from');
                    try {
                        assert.equal(await scalar(schema, runtimeArgs(14)), true);
                        assert.equal(await scalar(schema, [...runtimeArgs(14).slice(0,15),true,true,false,false,false,false,false]), false);
                    } finally { await db.exec('ROLLBACK'); }
                });
                await t.test('migration history and catalog mismatch', async () => {
                    const expected13 = [...runtimeArgs(14).slice(0,15),true,false,false,false,false,false,false];
                    assert.equal(await scalar(schema, expected13), false);
                });
            }
        }
        await db.exec('RESET ROLE');
        await t.test('session identity and exact owner membership', async () => {
            assert(await scalar(session, identity));
            for (const i of [0,1,2,3,5])
                assert.equal(await scalar(session, identity.map((v,j) => i === j ? 'wrong_identity' : v)), false);
            await db.exec('BEGIN; GRANT fixture_owner TO fixture_runtime WITH SET TRUE, INHERIT FALSE');
            try { assert.equal(await scalar(session, identity), false); }
            finally { await db.exec('ROLLBACK'); }
        });
        const deny = async (name, change) => t.test(name, async () => {
            await db.exec('BEGIN ISOLATION LEVEL REPEATABLE READ');
            try {
                await db.exec(change);
                assert.equal(await scalar(schema, runtimeArgs(35)), false);
            } finally { await db.exec('ROLLBACK'); }
        });
        for (const index of ['orchestration.scheduled_jobs_expiring_lease','accounting.member_credit_workspace_principal',
            'orchestration.work_sources_task_identity','accounting.resource_reservations_by_account',
            'orchestration.scheduled_jobs_work_reference','orchestration.clarification_fallback_from'])
            await deny('missing ' + index, 'DROP INDEX ' + index);
        await deny('malformed index', 'DROP INDEX orchestration.work_sources_task_identity; CREATE INDEX work_sources_task_identity ON orchestration.work_sources USING btree (payload)');
        await deny('incorrect owner', 'ALTER TABLE observability.operational_events OWNER TO postgres');
        await deny('excessive table privilege', 'GRANT UPDATE ON observability.operational_events TO fixture_runtime');
        await deny('missing required table', 'DROP TABLE orchestration.work_sources CASCADE');
        await deny('unexpected table', 'CREATE TABLE orchestration.unexpected(id int)');
        await deny('weak replacement security constraint', 'ALTER TABLE observability.operational_events DROP CONSTRAINT operational_security_decision, ADD CONSTRAINT operational_security_decision CHECK (sequence > 0)');
        await deny('missing kind constraint', 'ALTER TABLE observability.operational_events DROP CONSTRAINT operational_events_kind_check');
    } finally { await db.close(); }
});
