import assert from 'node:assert/strict';
import {randomUUID} from 'node:crypto';
import {readFile, readdir} from 'node:fs/promises';
import {pathToFileURL} from 'node:url';
import {verifiedMigrationInventory} from '../persistence/migration-inventory.mjs';

const {PGlite} = await import(pathToFileURL(process.argv[2]));
const directory = new URL('../../../src/Confluxor.Persistence.PostgreSql/Migrations/', import.meta.url);
const sql = new URL('../../Orchestrix.Persistence.PostgreSql/Migrations/Sql/', directory);
const adapter = await readFile(new URL('../PostgreSqlWorkspaceProviderPolicies.cs', directory), 'utf8');
const history = await readFile(new URL('MigrationHistorySql.cs', directory), 'utf8');
const literal = (source, marker) => source.slice(source.indexOf(marker)).match(/"""\s*([\s\S]*?)\s*"""/)[1];
const append = literal(adapter, 'else await RequireOneAsync(db,');
const columnDeclaration = adapter.match(/const string ProviderPolicyColumns =\s*("(?:[^"\\]|\\.)*"(?:\s*\+\s*"(?:[^"\\]|\\.)*")*);/);
assert(columnDeclaration, 'Missing production provider policy column declaration');
const columns = Array.from(columnDeclaration[1].matchAll(/"(?:[^"\\]|\\.)*"/g), portion => JSON.parse(portion[0])).join('');
const tables = adapter.match(/const string ProviderPolicyTables = "([^"]+)"\s*\+\s*"([^"]+)";/).slice(1).join('');
const latest = literal(adapter, 'private static async Task<ImmutableArray<WorkspaceProviderPolicy>> ReadProviderPoliciesAsync')
    .replace('{ProviderPolicyColumns}', columns).replace('{ProviderPolicyTables}', tables);
const metadata = 'orchestrix:portable-v1:migration-metadata', table = 'orchestrix:portable-v1:schema-migrations';
function bindSenderAuthorityConstants(sql, source) {
    const names = ['SenderAuthoritySignature', 'MeteredSenderAuthoritySignature', 'MeteredSenderAuthorityBody',
        'SenderAuthorityStandaloneBody', 'SenderAuthorityEngineeringBody', 'SenderAuthorityScalarBody'];
    for (const name of names) {
        const match = source.match(new RegExp('const string ' + name + ' = "([^"]+)";'));
        assert(match, 'Missing production portable boundary constant ' + name);
        sql = sql.replaceAll('{{' + name + '}}', match[1]);
    }
    assert(!sql.includes('{{'), 'Unresolved production portable boundary interpolation');
    return sql;
}
const boundarySource = await readFile(new URL('PortableBoundarySql.cs', directory), 'utf8');
const boundary = bindSenderAuthorityConstants(literal(boundarySource, 'static string Schema')
    .replaceAll('{{MigrationHistorySql.PortableMarker}}', metadata)
    .replaceAll('{{MigrationHistorySql.PortableTableMarker}}', table), boundarySource);
const bootstrap = literal(history, 'const string BootstrapSchema') + metadata +
    literal(history, 'const string BootstrapTable') + table + "';";

for (const portable of [false, true]) {
    const fixture = portable ? 'portable' : 'legacy';
    const owner = portable ? 'fixture_owner' : 'orchestrator_test_owner';
    const runtime = portable ? 'fixture_runtime' : 'orchestrator_test';
    const database = portable ? 'template1' : 'engineering_orchestrator_test';
    let db = new PGlite();
    let checks = 0;
    const check = (actual, expected) => { assert.deepEqual(actual, expected); checks++; };
    try {
        await db.exec(`CREATE ROLE ${owner} NOLOGIN NOINHERIT; CREATE ROLE ${runtime} LOGIN NOINHERIT CONNECTION LIMIT 10;`);
        if (portable) {
            await db.exec(`CREATE ROLE fixture_migrator LOGIN NOINHERIT CONNECTION LIMIT 3;
                GRANT ${owner} TO fixture_migrator WITH ADMIN FALSE, INHERIT FALSE, SET TRUE;
                ALTER DATABASE template1 IS_TEMPLATE false; ALTER DATABASE template1 OWNER TO ${owner};`);
        } else {
            await db.exec(`CREATE DATABASE ${database} OWNER ${owner}`);
            const seed = await db.dumpDataDir();
            await db.close();
            db = new PGlite({loadDataDir: seed, database});
        }
        await db.exec(`SET ROLE ${owner}; REVOKE ALL ON DATABASE ${database} FROM PUBLIC; GRANT CONNECT ON DATABASE ${database} TO ${runtime};
            REVOKE ALL ON SCHEMA public FROM PUBLIC; SET search_path=pg_catalog,pg_temp;`);
        if (portable) {
            await db.exec('GRANT CONNECT ON DATABASE template1 TO fixture_migrator');
            await db.exec(bootstrap);
        }
        const names = (await readdir(sql)).filter(name => portable === name.startsWith('portable.'))
            .sort((a, b) => parseInt(a.replace('portable.', '')) - parseInt(b.replace('portable.', '')));
        check(await verifiedMigrationInventory(directory, names, portable), true);
        for (const name of names) {
            await db.transaction(async tx => {
                await tx.query("SELECT set_config('orchestrix.runtime_role',$1,true)", [runtime]);
                await tx.exec(await readFile(new URL(name, sql), 'utf8'));
            });
        }
        if (portable) {
            await db.exec('RESET ROLE');
            const args = [owner, runtime, ...Array(20).fill(true)];
            const schema = async () => (await db.query(boundary, args, {rowMode: 'array'})).rows[0][0];
            check(await schema(), true);
            await db.exec('BEGIN; SET ROLE fixture_owner; GRANT UPDATE ON orchestration.workspace_provider_policy_events TO fixture_runtime; RESET ROLE');
            try { check(await schema(), false); }
            finally { await db.exec('ROLLBACK'); }
        }
        await db.exec(`RESET ROLE; SET ROLE ${runtime}`);
        const [workspace, foreign, actor, installation, first, second] = Array.from({length: 6}, () => randomUUID());
        const hash = 'a'.repeat(64);
        const query = (text, params = []) => db.query(text, params, {rowMode: 'array'}).then(result => result.rows);
        const insert = (scope, version, operation, allowed) =>
            query(append, [scope, version, operation, actor, installation, hash, hash, allowed, new Date().toISOString()]);
        check(await query(latest, [[workspace]]), []);
        await insert(workspace, 1, first, ['primary']);
        await insert(foreign, 1, first, ['alternate']);
        check(await query(latest, [[workspace]]), [[workspace, 1, first, ['primary'], hash, null, null, null, null, false]]);
        await assert.rejects(insert(workspace, 2, first, []), error => error.code === '23505'); checks++;
        await assert.rejects(insert(workspace, 1, second, []), error => error.code === '23505'); checks++;
        await insert(workspace, 2, second, []);
        check(await query(latest, [[workspace]]), [[workspace, 2, second, [], hash, null, null, null, null, false]]);
        check(await query(latest, [[foreign]]), [[foreign, 1, first, ['alternate'], hash, null, null, null, null, false]]);
        for (const statement of ['UPDATE orchestration.workspace_provider_policy_events SET revision=105',
            'DELETE FROM orchestration.workspace_provider_policy_events', 'TRUNCATE orchestration.workspace_provider_policy_events']) {
            await assert.rejects(db.exec(statement), error => error.code === '42501'); checks++;
        }
        const snapshot = await db.dumpDataDir();
        await db.close();
        db = new PGlite({loadDataDir: snapshot, database});
        check(await query(latest, [[workspace]]), [[workspace, 2, second, [], hash, null, null, null, null, false]]);
        console.log(`${fixture} provider policy SQL and physical snapshot: ${checks} checks passed.`);
    } finally {
        await db.close();
    }
}
