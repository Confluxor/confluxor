// Exercise the actual production projection against a disposable relational fixture.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';
const {PGlite} = await import(pathToFileURL(process.argv[2]));
const sql = readFileSync(new URL('../../../src/Orchestrix.Persistence.PostgreSql/PostgreSqlPersonalGovernance.cs',import.meta.url),'utf8')
  .match(/db\.Command\("""\s+([\s\S]*?)\s+"""/)[1];
const db = new PGlite();
const id = n => '10000000-0000-0000-0000-'+String(n).padStart(12,'0');
const [workspace,task,run,actor] = [1,2,3,4].map(id);
const now = '2026-12-09T12:00:00Z';
await db.exec(`CREATE SCHEMA observability;
  CREATE TABLE observability.operational_events(workspace_id uuid,task_id uuid,run_id uuid,
  governance jsonb,observed_at timestamptz,persisted_at timestamptz,sequence bigserial)`);
async function add(n,change={},w=workspace,t=task,r=run,persisted=now) {
  const governance = {request:id(n),rule:14,outcome:1,actor,workspace,version:1,...change};
  await db.query('INSERT INTO observability.operational_events(workspace_id,task_id,run_id,governance,observed_at,persisted_at) VALUES ($1,$2,$3,$4,$5,$6)',
    [w,t,r,JSON.stringify(governance),now,persisted]);
}
const page = async (after=0,limit=25) => (await db.query(sql,[workspace,task,run,actor,id(after),workspace,limit,now])).rows;
try {
  await add(10); await add(11,{recipient:actor});await add(10,{outcome:4});
  await add(12,{actor:id(7)});await add(13,{recipient:id(7)});await add(14,{privilegedEffect:{rule:'restricted'}});
  await add(15,{deployment:id(6)});await add(16,{workspace:id(8)});await add(17,{version:2});
  await add(18,{},id(8));await add(19,{},workspace,id(8));await add(20,{},workspace,task,id(8));
  await add(21,{},workspace,task,run,'2026-12-10T12:00:00Z');await add(22,{actor:null});
  await add(23);await add(23,{recipient:id(8)});await add(24);await add(24,{version:2});
  await add(25,{recipient:actor,workspace:null});
  const visible = await page();
  assert.deepEqual(visible.map(x=>x.request),[10,11,25].map(id));
  console.log('PASS exact tenant, run, task, actor and recipient including null-attribution, privileged and installation exclusion');
  assert.deepEqual((await page(0,2)).map(x=>x.request),[10,11].map(id));
  assert.deepEqual((await page(11,2)).map(x=>x.request),[25].map(id));
  console.log('PASS ordered bounded pagination and exclusive cursor');
  assert.equal(visible[0].outcome,4);
  console.log('PASS latest decision, including withholding superseded rows, and database watermark');
} finally { await db.close(); }
