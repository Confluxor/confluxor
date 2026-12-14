import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { readFile } from 'node:fs/promises';
import { pathToFileURL } from 'node:url';

const { PGlite } = await import(pathToFileURL(process.argv[2]));
const root = new URL('../../../src/Confluxor.Persistence.PostgreSql/', import.meta.url);
const storage = await readFile(new URL('PostgreSqlEngineeringGeneration.cs', root), 'utf8');
const insert = storage.match(/"""\s*(INSERT INTO orchestration\.telemetry_profiles[\s\S]+?)\s*"""/)[1];
const boundary = await readFile(new URL('Migrations/PortableBoundarySql.cs', root), 'utf8');
const begin = boundary.indexOf("AND (to_regclass('orchestration.telemetry_profiles') IS NULL OR (");
const end = boundary.indexOf("AND (to_regclass('orchestration.installation_stop_policy')", begin);
const shape = 'SELECT ' + boundary.slice(begin + 4, end).trim() + ' AS verified';
const sql = name => readFile(new URL('../Orchestrix.Persistence.PostgreSql/Migrations/Sql/' + name + '.sql', root), 'utf8');

for (const [telemetryMigration, engineeringMigration] of [
  ['32__telemetry_profiles', '24__engineering_generation'],
  ['portable.1032__telemetry_profiles', 'portable.1024__engineering_generation'],
]) {
  let db = new PGlite();
  try {
    await db.exec('CREATE ROLE fixture_runtime; CREATE SCHEMA orchestration; GRANT USAGE ON SCHEMA orchestration TO fixture_runtime');
    for (const name of [engineeringMigration, telemetryMigration]) {
      const ddl = await sql(name);
      await db.transaction(async tx => {
        await tx.query("SELECT set_config('orchestrix.runtime_role','fixture_runtime',true)");
        await tx.exec(ddl);
      });
    }
    assert.equal((await db.query(shape)).rows[0].verified, true);
    console.log('PASS ' + telemetryMigration + ' exact schema boundary');
    await db.exec('SET ROLE fixture_runtime');
    const [deployment, first, second, actor, baseline, variant] = Array.from({length:6}, randomUUID);
    const staged = [deployment, 1, first, actor, 1, 0, 'a'.repeat(64), variant, 'b'.repeat(64)];
    await db.query(insert.replace('telemetry_profiles', 'engineering_generation'), staged);
    await db.query(insert, staged);
    await assert.rejects(db.query(insert, [deployment, 2, first, ...staged.slice(3)]), {code:'23505'});
    await assert.rejects(db.query(insert, [deployment, 2, second, actor, 2, 2, staged[6], variant, staged[8]]), {code:'23514'});
    await db.query(insert, [deployment, 2, second, actor, 2, 1, staged[6], variant, staged[8]]);
    await db.query(insert, [deployment, 3, randomUUID(), actor, 3, 0, staged[6], baseline, 'c'.repeat(64)]);
    assert.equal((await db.query('SELECT count(*)::int FROM orchestration.engineering_generation')).rows[0].count, 1);
    await assert.rejects(db.exec('UPDATE orchestration.telemetry_profiles SET action=3'), {code:'42501'});
    await assert.rejects(db.exec('DELETE FROM orchestration.telemetry_profiles'), {code:'42501'});
    console.log('PASS ' + telemetryMigration + ' independently versioned append-only authority');
    const image = await db.dumpDataDir();
    await db.close();
    db = new PGlite({loadDataDir:image});
    await db.exec('SET ROLE fixture_runtime');
    const selected = (await db.query('SELECT generation_id FROM orchestration.telemetry_profiles WHERE deployment_id=$1 AND action IN (2,3) ORDER BY version DESC LIMIT 1',
      [deployment])).rows[0];
    assert.equal(selected.generation_id, baseline);
    console.log('PASS ' + telemetryMigration + ' exact rollback selection survives reopening');
  } finally { await db.close(); }
}
