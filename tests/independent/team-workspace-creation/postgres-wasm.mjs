import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { pathToFileURL } from 'node:url';

const packageEntry = process.argv[2];
if (!packageEntry) throw new Error('Pass the absolute entry for the vetted PostgreSQL 17 WASM package.');
const { PGlite } = await import(pathToFileURL(packageEntry).href);
const repo = new URL('../../../', import.meta.url);
const source = (name) => readFile(new URL(name, repo), 'utf8');
const migration = (name) => source('src/Orchestrix.Persistence.PostgreSql/Migrations/Sql/' + name + '.sql');
const persist = await source('src/Orchestrix.Persistence.PostgreSql/PostgreSqlTeamWorkspaceCreation.cs');
const scheduling = await source('src/Orchestrix.Persistence.PostgreSql/PostgreSqlSchedulingStorage.cs');
const nameRead = await source('src/Orchestrix.Persistence.PostgreSql/PostgreSqlWorkspaceNames.cs');
const boundary = await source('src/Orchestrix.Persistence.PostgreSql/Migrations/PortableBoundarySql.cs');

function statement(text, start) {
  const matches = [...text.matchAll(/"""\s*([\s\S]*?)\s*"""/gu)].filter(([, sql]) => sql.startsWith(start));
  assert.equal(matches.length, 1, start);
  return matches[0][1];
}

const membership = statement(scheduling, 'INSERT INTO orchestration.workspace_membership_events');
const name = statement(persist, 'INSERT INTO orchestration.workspace_name_events');
const receipt = statement(persist, 'INSERT INTO orchestration.team_workspace_creation');
const lookup = statement(persist, 'SELECT workspace_id,command_digest');
const projection = statement(nameRead, 'SELECT c.workspace_id,n.display_name');
const start = boundary.indexOf("AND (to_regclass('orchestration.team_workspace_creation') IS NULL OR (");
const end = boundary.indexOf("AND (to_regclass('orchestration.workspace_name_events') IS NULL OR (", start);
assert(start > 0 && end > start);
const shape = 'SELECT ' + boundary.slice(start + 4, end).trim() + ' AS verified';
const uuid = (n) => '00000000-0000-4000-8000-' + String(n).padStart(12, '0');
const [team, actor, deployment, operation, neighbor, rolledBack] = [1, 2, 3, 4, 5, 6].map(uuid);
const seal = 'a'.repeat(64);

for (const [label, file] of [['legacy', '30__team_workspace_creation'], ['portable', 'portable.1030__team_workspace_creation']]) {
  const pg = await PGlite.create();
  try {
    const version = (await pg.query('SHOW server_version')).rows[0].server_version;
    assert.match(version, /^17(?:\.|$)/u);
    await pg.exec("CREATE SCHEMA orchestration; CREATE ROLE fixture_runtime; GRANT USAGE ON SCHEMA orchestration TO fixture_runtime; SELECT set_config('orchestrix.runtime_role','fixture_runtime',false)");
    // The membership migration's table body is identical in both lineages. This probe uses
    // the isolated test runtime solely for the three exact insertion statements.
    await pg.exec(await migration('portable.1005__workspace_membership'));
    await pg.exec(await migration('portable.1027__workspace_name_events'));
    await pg.exec(await migration(file));
    assert.equal((await pg.query(shape)).rows[0].verified, true);

    const rights = await pg.query(`SELECT
      has_table_privilege('fixture_runtime','orchestration.team_workspace_creation','SELECT') AS r,
      has_table_privilege('fixture_runtime','orchestration.team_workspace_creation','INSERT') AS i,
      has_table_privilege('fixture_runtime','orchestration.team_workspace_creation','UPDATE') AS u,
      has_table_privilege('fixture_runtime','orchestration.team_workspace_creation','DELETE') AS d,
      has_table_privilege('fixture_runtime','orchestration.team_workspace_creation','TRUNCATE') AS t`);
    assert.deepEqual(rights.rows, [{ r: true, i: true, u: false, d: false, t: false }]);
    await pg.exec('SET ROLE fixture_runtime');

    const create = async (sql, workspace, founder, request) => {
      await sql.query(membership, [workspace, founder, 1, 1, 1, null, new Date()]);
      await sql.query(name, [workspace, deployment, founder, request, seal, 'Named Team']);
      await sql.query(receipt, [deployment, founder, request, workspace, seal]);
    };
    await pg.transaction(tx => create(tx, team, actor, operation));
    assert.deepEqual((await pg.query(lookup, [deployment, actor, operation])).rows,
      [{ workspace_id: team, command_digest: seal }]);
    assert.equal((await pg.query(lookup, [deployment, neighbor, operation])).rows.length, 0);
    assert.deepEqual((await pg.query(projection, [[team]])).rows, [{ workspace_id: team, display_name: 'Named Team' }]);
    assert.equal((await pg.query(projection, [[neighbor]])).rows.length, 0);

    await assert.rejects(pg.transaction(tx => create(tx, rolledBack, actor, operation)));
    const rolledBackRows = await pg.query(`SELECT
      (SELECT count(*)::int FROM orchestration.workspace_membership_events WHERE workspace_id=$1) AS membership,
      (SELECT count(*)::int FROM orchestration.workspace_name_events WHERE workspace_id=$1) AS names`, [rolledBack]);
    assert.deepEqual(rolledBackRows.rows, [{ membership: 0, names: 0 }]);
    await assert.rejects(pg.exec("DELETE FROM orchestration.team_workspace_creation"));
    await assert.rejects(pg.query(receipt, [deployment, neighbor, operation, team, seal]));
    await assert.rejects(pg.query(receipt, [deployment, neighbor, operation, rolledBack, 'invalid']));

    await pg.exec('RESET ROLE; ALTER TABLE orchestration.team_workspace_creation DROP CONSTRAINT team_workspace_creation_workspace_id_key');
    assert.equal((await pg.query(shape)).rows[0].verified, false);
    console.log(`${label} PostgreSQL ${version}: 12 SQL boundary checks passed.`);
  } finally {
    await pg.close();
  }
}
