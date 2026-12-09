import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { pathToFileURL } from 'node:url';

const { PGlite } = await import(pathToFileURL(process.argv[2]));
const source = await readFile(new URL('../../../src/Orchestrix.Persistence.PostgreSql/PostgreSqlDeliveryObservation.cs', import.meta.url), 'utf8');
const sql = source.match(/db\.Command\("""\s+([\s\S]*?)\s+"""/)[1];
const [workspace, destination, foreign] = [1, 2, 3].map(number => '10000000-0000-0000-0000-' + String(number).padStart(12, '0'));
const db = new PGlite();
try {
  await db.exec(`CREATE SCHEMA observability;
    CREATE TABLE observability.operational_consumers(workspace_id uuid,destination_id uuid,expired bigint,cursor_value bigint,
      PRIMARY KEY(workspace_id,destination_id));
    CREATE TABLE observability.operational_events(workspace_id uuid,sequence bigint,PRIMARY KEY(workspace_id,sequence));
    CREATE ROLE fixture_runtime; GRANT USAGE ON SCHEMA observability TO fixture_runtime;
    GRANT SELECT ON ALL TABLES IN SCHEMA observability TO fixture_runtime;`);
  await db.exec('SET ROLE fixture_runtime');
  assert.deepEqual((await db.query(sql, [workspace, destination])).rows, []);
  console.log('PASS missing durable consumer is withheld');
  await db.exec('RESET ROLE');
  await db.query('INSERT INTO observability.operational_consumers VALUES($1,$2,7,11),($3,$2,123,1),($1,$3,456,1)', [workspace, destination, foreign]);
  await db.query('INSERT INTO observability.operational_events VALUES($1,11),($2,20)', [workspace, foreign]);
  await db.exec('SET ROLE fixture_runtime');
  const idle = (await db.query(sql, [workspace, destination])).rows[0];
  assert.equal(Number(idle.expired), 7);
  assert.equal(idle.exists, false);
  console.log('PASS exact scope distinguishes durable losses from foreign events and acknowledged rows');
  await db.exec('RESET ROLE');
  await db.query('INSERT INTO observability.operational_events VALUES($1,12)', [workspace]);
  await db.exec('SET ROLE fixture_runtime');
  const pending = (await db.query(sql, [workspace, destination])).rows[0];
  assert.equal(Number(pending.expired), 7);
  assert.equal(pending.exists, true);
  console.log('PASS actual retained evidence sets pending without changing the loss total');
} finally { await db.close(); }
