import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { pathToFileURL } from 'node:url';

const packageEntry = process.argv[2];
if (!packageEntry) throw new Error('Provide the vetted PostgreSQL 17 WASM module as an absolute path.');
const { PGlite } = await import(pathToFileURL(packageEntry).href);
const repo = new URL('../../../', import.meta.url);
const source = (name) => readFile(new URL(name, repo), 'utf8');
const persistence = await source('src/Orchestrix.Persistence.PostgreSql/PostgreSqlWorkspaceProviderDelegations.cs');
const boundary = await source('src/Orchestrix.Persistence.PostgreSql/Migrations/PortableBoundarySql.cs');
const find = (prefix) => [...persistence.matchAll(/"""\s*([\s\S]*?)\s*"""/gu)].find(([, sql]) => sql.startsWith(prefix))[1];
const insert = find('INSERT INTO orchestration.workspace_provider_read_delegations');
const latest = find('SELECT deployment_id,actor_id');
const relation = 'orchestration.workspace_provider_read_delegations';
const start = boundary.indexOf(`AND (to_regclass('${relation}') IS NULL OR (`);
const end = boundary.indexOf("AND (to_regclass('orchestration.team_workspace_creation') IS NULL OR (", start);
assert(start > 0 && end > start);
const shape = 'SELECT ' + boundary.slice(start + 4, end).trim() + ' AS verified';
const uuid = (n) => '00000000-0000-4000-8000-' + String(n).padStart(12, '0');
const [deployment, workspace, principal, actor, op, activation, neighbor, revoke, bad, otherWorkspace] =
  [1, 2, 3, 4, 5, 6, 7, 8, 9, 10].map(uuid);
const digest = 'a'.repeat(64);
for (const [lineage, filename] of [['legacy', '31__workspace_provider_read_delegations'], ['portable', 'portable.1031__workspace_provider_read_delegations']]) {
  const pg = await PGlite.create();
  try {
    const version = (await pg.query('SHOW server_version')).rows[0].server_version;
    assert.match(version, /^17(?:\.|$)/u);
    await pg.exec("CREATE SCHEMA orchestration; CREATE ROLE fixture_runtime; GRANT USAGE ON SCHEMA orchestration TO fixture_runtime; SELECT set_config('orchestrix.runtime_role','fixture_runtime',false)");
    await pg.exec(await source('src/Orchestrix.Persistence.PostgreSql/Migrations/Sql/' + filename + '.sql'));
    assert.equal((await pg.query(shape)).rows[0].verified, true);
    const privileges = await pg.query(`SELECT
      has_table_privilege('fixture_runtime','${relation}','SELECT') AS read,
      has_table_privilege('fixture_runtime','${relation}','INSERT') AS append,
      has_table_privilege('fixture_runtime','${relation}','UPDATE') AS change,
      has_table_privilege('fixture_runtime','${relation}','DELETE') AS erase`);
    assert.deepEqual(privileges.rows, [{ read: true, append: true, change: false, erase: false }]);
    await pg.exec('SET ROLE fixture_runtime');
    const active = [deployment, workspace, principal, actor, 1, op, activation, 7, 2, true, '2027-01-01T00:00:00Z', digest];
    await pg.query(insert, active);
    const row = (await pg.query(latest, [workspace, principal, null])).rows[0];
    assert.equal(row.actor_id, actor);
    assert.equal(row.activation_id, activation);
    assert.equal(row.expires_at.toISOString(), '2027-01-01T00:00:00.000Z');
    assert.equal((await pg.query(latest, [workspace, neighbor, null])).rows.length, 0);
    assert.equal((await pg.query(latest, [otherWorkspace, principal, null])).rows.length, 0);
    const invalid = [...active];
    invalid[4] = 2; invalid[5] = bad; invalid[9] = false;
    await assert.rejects(pg.query(insert, invalid));
    invalid[10] = null; invalid[5] = op;
    await assert.rejects(pg.query(insert, invalid));
    invalid[5] = revoke;
    await pg.query(insert, invalid);
    assert.equal((await pg.query(latest, [workspace, principal, null])).rows[0].active, false);
    assert.equal((await pg.query(latest, [workspace, principal, op])).rows[0].active, true);
    await assert.rejects(pg.exec(`DELETE FROM ${relation}`));
    await pg.exec('RESET ROLE');
    const named = await pg.query("SELECT quote_ident(conname) AS name FROM pg_constraint WHERE conrelid=$1::regclass AND contype='u'", [relation]);
    assert.equal(named.rows.length, 1);
    await pg.exec(`ALTER TABLE ${relation} DROP CONSTRAINT ${named.rows[0].name}`);
    assert.equal((await pg.query(shape)).rows[0].verified, false);
    console.log(`${lineage} PostgreSQL ${version}: 13 SQL boundary checks passed.`);
  } finally { await pg.close(); }
}
