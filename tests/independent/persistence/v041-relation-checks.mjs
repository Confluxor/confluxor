import { bindSchemaConstants } from './migration-inventory.mjs';
// Run with node tests/independent/persistence/v041-relation-checks.mjs /path/to/pglite/dist/index.js
import assert from 'node:assert/strict';
import { readFileSync, readdirSync } from 'node:fs';
import { resolve } from 'node:path';
import { test } from 'node:test';
import { pathToFileURL } from 'node:url';

const { PGlite } = await import(pathToFileURL(resolve(process.argv[2])));
const sqlDirectory = 'src/Orchestrix.Persistence.PostgreSql/Migrations/Sql';
const directory = 'src/Confluxor.Persistence.PostgreSql/';
const source = readFileSync(directory + 'PostgreSqlConnectionSource.cs', 'utf8');
const migrations = directory + 'Migrations/';
const boundary = readFileSync(migrations + 'PortableBoundarySql.cs', 'utf8');
const history = readFileSync(migrations + 'MigrationHistorySql.cs', 'utf8');
const names = [
    'orchestration.scheduler_state', 'orchestration.work_sources', 'orchestration.draft_publication_intents',
    'orchestration.draft_publication_events', 'observability.reporting_events', 'observability.operational_events',
    'observability.incident_transitions'
];

function literal(text, declaration) {
    const start = text.indexOf(declaration);
    assert.notEqual(start, -1, declaration);
    return text.slice(start).match(/"""\s*([\s\S]*?)\s*"""/)[1];
}

const sql = literal(source, 'using var command = PostgreSqlMigrationSession.Command(connection, transaction, """');
const bindings = [...source.match(/RuntimeRelationNames\s*=\s*\[([^\]]+)\]/)[1].matchAll(/"([^"]+)"/g)].map(m => m[1]);
const session = literal(boundary, 'const string Session');
const schema = bindSchemaConstants(literal(boundary, 'static string Schema')
    .replaceAll('{{MigrationHistorySql.PortableMarker}}', 'orchestrix:portable-v1:migration-metadata')
    .replaceAll('{{MigrationHistorySql.PortableTableMarker}}', 'orchestrix:portable-v1:schema-migrations'),
    readFileSync("src/Confluxor.Persistence.PostgreSql/Migrations/PortableBoundarySql.cs", "utf8"),
    readFileSync("src/Confluxor.Core/PersonalBuildLimits.cs", "utf8"));
const bootstrap = literal(history, 'const string BootstrapSchema') + 'orchestrix:portable-v1:migration-metadata'
    + literal(history, 'const string BootstrapTable') + "orchestrix:portable-v1:schema-migrations';";
const rows = async (db, query, args = []) => (await db.query(query, args, {rowMode: 'array'})).rows;
const probes = async db => {
    const result = await rows(db, sql, bindings);
    assert.equal(result.length, 1);
    return result[0];
};

await test('each schema-qualified stage predicate and all 128 presence combinations match seven scalar queries', async () => {
    const db = new PGlite();
    try {
        assert.deepEqual(bindings, names);
        assert.equal(sql.split(';').length, 1);
        await db.exec('CREATE SCHEMA orchestration; CREATE SCHEMA observability; SET search_path=pg_catalog,pg_temp');
        // Unqualified temporary shadows must never satisfy a missing stage marker.
        for (const name of names) await db.exec('CREATE TEMP TABLE ' + name.split('.')[1] + '(id int)');
        for (let mask = 0; mask < 1 << names.length; mask++) {
            await db.exec('BEGIN ISOLATION LEVEL REPEATABLE READ');
            try {
                const expected = names.map((_, index) => Boolean(mask & (1 << index)));
                for (const [index, name] of names.entries()) {
                    if (expected[index]) await db.exec('CREATE TABLE ' + name + '(id int)');
                }
                const scalars = [];
                for (const name of names) {
                    scalars.push((await rows(db, "SELECT to_regclass('" + name + "') IS NOT NULL"))[0][0]);
                }
                assert.deepEqual(scalars, expected);
                assert.deepEqual(await probes(db), expected);
            } finally { await db.exec('ROLLBACK'); }
        }
    } finally { await db.close(); }
});

const owner = 'fixture_owner';
const runtime = 'fixture_runtime';
const migrator = 'fixture_migrator';
const identity = ['template1', owner, migrator, runtime, 'fixture_other', 'postgres', 10];
async function securityFixture(migrationCount = 35) {
    const db = new PGlite();
    try {
        await db.exec(`
            CREATE ROLE fixture_owner NOLOGIN NOINHERIT;
            CREATE ROLE fixture_migrator LOGIN NOINHERIT CONNECTION LIMIT 3;
            CREATE ROLE fixture_runtime LOGIN NOINHERIT CONNECTION LIMIT 10;
            GRANT fixture_owner TO fixture_migrator WITH ADMIN FALSE, INHERIT FALSE, SET TRUE;
            ALTER DATABASE template1 IS_TEMPLATE false;
            ALTER DATABASE template1 OWNER TO fixture_owner;
            SET ROLE fixture_owner;
            REVOKE ALL ON DATABASE template1 FROM PUBLIC;
            GRANT CONNECT ON DATABASE template1 TO fixture_migrator, fixture_runtime;
            REVOKE ALL ON SCHEMA public FROM PUBLIC;
            SET orchestrix.runtime_role='fixture_runtime';
        `);
        await db.exec(bootstrap);
        const stages = readdirSync(sqlDirectory).filter(name => name.startsWith('portable.')).sort();
        assert.equal(stages.length, 53);
        assert.deepEqual(stages.slice(-16), ['portable.1036__project_execution.sql', 'portable.1037__project_profiles.sql', 'portable.1038__engineering_run_intents.sql', 'portable.1039__engineering_source_baselines.sql', 'portable.1040__remote_build_verification.sql', 'portable.1041__subscription_input_limits.sql', 'portable.1042__subscription_sender_authority.sql', 'portable.1043__subscription_sender_engineering_scope.sql', 'portable.1044__subscription_sender_checkpoint_scalars.sql', 'portable.1045__metered_sender_authority.sql', 'portable.1046__subscription_sender_author_recovery.sql', 'portable.1047__subscription_sender_recovery_continuity.sql', 'portable.1048__subscription_sender_execution_budget.sql', 'portable.1049__stored_subscription_input_limits.sql', 'portable.1050__subscription_sender_checkpoint_flag.sql', 'portable.1051__engineering_task_execution.sql']);
        for (const stage of stages.slice(0, migrationCount)) {
            await db.exec(readFileSync(sqlDirectory + '/' + stage, 'utf8'));
        }
        await db.exec('RESET ROLE; SET search_path=pg_catalog,pg_temp');
        return db;
    } catch (error) { await db.close(); throw error; }
}

// PGlite's standalone backend restricts non-superuser system-catalog reads. Exercise
// the actual SQL as the fixture login; ownership and effective ACLs target the runtime role.
async function boundaryDecision(db, expected = identity, change) {
    await db.exec('BEGIN ISOLATION LEVEL REPEATABLE READ' + (change ? '' : ' READ ONLY'));
    try {
        if (change) await db.exec(change);
        const [scheduling, work, intents, events, reporting, operational, incidents] = await probes(db);
        const sessionRows = await rows(db, session, expected);
        if (sessionRows.length !== 1 || sessionRows[0][0] !== true) return false;
        const result = await rows(db, schema, [owner, runtime, true, true, true, scheduling, scheduling,
            scheduling, work, work, intents, events, reporting, operational, incidents,
            null, null, null, null, null, null, null]);
        return result.length === 1 && result[0][0] === true;
    } finally { await db.exec('ROLLBACK'); }
}

await test('fully migrated portable runtime identity, privileges and missing relations', async t => {
    const db = await securityFixture();
    try {
        await t.test('current database, login and runtime privilege boundary pass', async () => assert.equal(await boundaryDecision(db), true));
        await t.test('wrong database fails closed', async () => {
            const wrong = [...identity]; wrong[0] = 'other_database';
            assert.equal(await boundaryDecision(db, wrong), false);
        });
        await t.test('wrong login fails closed', async () => {
            const wrong = [...identity]; wrong[5] = migrator;
            assert.equal(await boundaryDecision(db, wrong), false);
        });
        for (const name of names) {
            await t.test('dropping ' + name + ' invalidates the current schema', async () => {
                assert.equal(await boundaryDecision(db, identity, 'DROP TABLE ' + name + ' CASCADE'), false);
            });
        }
        await t.test('privilege drift fails closed despite all seven positive markers', async () => {
            assert.equal(await boundaryDecision(db, identity,
                'SET LOCAL ROLE fixture_owner; GRANT UPDATE ON observability.operational_events TO fixture_runtime; RESET ROLE'), false);
        });
        await t.test('owner drift fails closed', async () => {
            assert.equal(await boundaryDecision(db, identity,
                'ALTER TABLE observability.reporting_events OWNER TO postgres'), false);
        });
        await t.test('multiple dropped relations fail closed', async () => {
            assert.equal(await boundaryDecision(db, identity,
                'DROP TABLE orchestration.work_sources, observability.reporting_events CASCADE'), false);
        });
    } finally { await db.close(); }
});

await test('portable runtime preserves earlier stage decisions', async t => {
    // Scheduling selects clarification and membership together; work sources select member credits.
    for (const [stage, expected] of [[2, true], [3, false], [4, false], [5, true], [6, false],
                                      [7, true], [8, true], [9, true], [10, true], [11, true], [12, true]]) {
        await t.test('migration ' + (1000 + stage), async () => {
            const db = await securityFixture(stage);
            try { assert.equal(await boundaryDecision(db), expected); }
            finally { await db.close(); }
        });
    }
});

await test('simultaneous independent catalogs retain their own relation results', async () => {
    const dbs = [new PGlite(), new PGlite()];
    try {
        await Promise.all(dbs.map((db, index) => db.exec('CREATE SCHEMA orchestration; CREATE SCHEMA observability;' +
            'CREATE TABLE ' + names[index] + '(id int)')));
        for (let i = 0; i < 8; i++) {
            const results = await Promise.all(dbs.map(probes));
            for (const [index, result] of results.entries()) assert.deepEqual(result, names.map((_, n) => n === index));
        }
    } finally { await Promise.all(dbs.map(db => db.close())); }
});
