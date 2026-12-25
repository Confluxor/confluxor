import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';

const pinned = process.env.CONFLUXOR_TEST_PGLITE_MODULE;
const { PGlite } = await import(pinned ? pathToFileURL(pinned).href : '@electric-sql/pglite');

const source = new URL('../../../src/Confluxor.Persistence.PostgreSql/', import.meta.url);
const read = name => readFileSync(new URL(name, source), 'utf8');
const shape = read('Migrations/PortableBoundarySql.cs').match(/AND \(to_regclass\('accounting.funding_allocation_events'\) IS NULL OR \([\s\S]+?(?=\s+AND \(to_regclass\('accounting.funding_wake_progress')/)[0];
const accountRows = read('PostgreSqlSchedulingStorage.cs').match(/const string accountRows = """([\s\S]+?)""";/)[1];
const pool = '10000000-0000-4000-8000-000000000001';
const account = '10000000-0000-4000-8000-000000000002';
const other = '10000000-0000-4000-8000-000000000003';
const workspace = '10000000-0000-4000-8000-000000000004';
const deployment = '10000000-0000-4000-8000-000000000005';
const first = '10000000-0000-4000-8000-000000000006';
const second = '10000000-0000-4000-8000-000000000007';

for (const migration of ['34__funding_allocations.sql', 'portable.1034__funding_allocations.sql']) {
  const db = new PGlite();
  try {
    await db.exec(`
      CREATE SCHEMA accounting;
      CREATE ROLE allocation_test_runtime;
      CREATE TABLE accounting.capacity_accounts(account_id uuid PRIMARY KEY, scope smallint, scope_id text,
        task_project_id uuid, resource_kind smallint, currency text, quota_window text, capacity numeric,
        initial_consumed numeric, consumed numeric, reserved numeric, starts_at timestamptz, ends_at timestamptz);
      CREATE TABLE accounting.global_funding_ceilings(account_id uuid, version bigint, ceiling numeric);
      CREATE TABLE accounting.resource_reservations(account_id uuid, reserved_amount numeric, settlement_basis smallint);
      GRANT USAGE ON SCHEMA accounting TO allocation_test_runtime;
      GRANT SELECT ON accounting.capacity_accounts,accounting.global_funding_ceilings,accounting.resource_reservations TO allocation_test_runtime;
    `);
    await db.query(`INSERT INTO accounting.capacity_accounts VALUES
      ($1,0,'',null,0,'USD',null,100,0,20,50,null,null),
      ($2,2,'@workspace:example',null,0,'USD',null,0,0,20,50,null,null),
      ($3,2,'@workspace:example',null,1,'USD',null,60,0,7,10,null,null)`, [pool, account, other]);
    await db.query('INSERT INTO accounting.global_funding_ceilings VALUES ($1,1,90)', [pool]);
    await db.query('INSERT INTO accounting.resource_reservations VALUES ($1,3,2),($1,4,2),($1,5,1),($1,6,null)', [other]);
    await db.exec(`BEGIN; SELECT set_config('orchestrix.runtime_role','allocation_test_runtime',true);
      ${readFileSync(new URL('../../../src/Orchestrix.Persistence.PostgreSql/Migrations/Sql/' + migration, import.meta.url), 'utf8')} COMMIT;
      SET search_path=pg_catalog,pg_temp; SET ROLE allocation_test_runtime;`);
    assert.equal((await db.query('SELECT true ' + shape + ' AS valid')).rows[0].valid, true, migration + ' portable shape');
    for (const [version, operation, ceiling] of [[1, first, 82], [2, second, 78]]) {
      await db.query('INSERT INTO accounting.funding_allocation_events VALUES ($1,$2,$3,$4,\'{}\')', [pool, version, operation, deployment]);
      await db.query('INSERT INTO accounting.funding_allocation_positions VALUES ($1,$2,$3,$4,$5)', [account, pool, version, workspace, ceiling]);
    }
    const found = (await db.query(accountRows)).rows;
    assert.deepEqual(found.map(row => [row.account_id, row.capacity, row.consumed, row.reserved, row.case, row.coalesce]), [
      [pool, '100', '20', '50', '90', '0'], [account, '0', '20', '50', '78', '0'], [other, '60', '7', '10', null, '7']
    ]);
    await assert.rejects(db.query('INSERT INTO accounting.funding_allocation_events VALUES ($1,3,$2,$3,\'{}\')', [pool, first, deployment]), { code: '23505' });
    await assert.rejects(db.query('UPDATE accounting.funding_allocation_positions SET ceiling=0'), { code: '42501' });
    await assert.rejects(db.query('DELETE FROM accounting.funding_allocation_events'), { code: '42501' });
    assert.equal((await db.query('SELECT count(*) AS count FROM accounting.funding_allocation_events')).rows[0].count, 2);
    console.log('PASS ' + migration + ' portable shape, append-only role, duplicate operation, latest scheduler ceiling and untouched exposure');
  } finally {
    await db.close();
  }
}
