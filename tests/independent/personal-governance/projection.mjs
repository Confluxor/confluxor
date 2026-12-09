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
const migration = name => readFileSync(new URL('../../../src/Orchestrix.Persistence.PostgreSql/Migrations/Sql/'+name+'__personal_governance_seek.sql',import.meta.url),'utf8');
assert.equal(migration('28'),migration('portable.1028'));
const now = '2026-12-09T12:00:00Z';
await db.exec(`CREATE SCHEMA observability;
  CREATE TABLE observability.operational_events(workspace_id uuid,task_id uuid,run_id uuid,
  governance jsonb,observed_at timestamptz,persisted_at timestamptz,sequence bigserial)`);
await db.exec(migration('28'));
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
  // Expiring the operational row must not turn the separately custodied archive into a read source.
  await db.exec('CREATE SCHEMA custody; CREATE TABLE custody.governance_archive AS SELECT * FROM observability.operational_events WITH NO DATA');
  await db.query("WITH removed AS (DELETE FROM observability.operational_events WHERE governance->>'request'=$1 RETURNING *) INSERT INTO custody.governance_archive SELECT * FROM removed",[id(11)]);
  assert.equal((await db.query("SELECT count(*)::int AS n FROM custody.governance_archive")).rows[0].n,1);
  assert.deepEqual((await page()).map(x=>x.request),[10,25].map(id));
  console.log('PASS expired operational decision remains solely in separately held archival fixture');
  // Ten thousand entries include a long revision chain, other actors and distinct requests for this exact run.
  await db.query(`INSERT INTO observability.operational_events(workspace_id,task_id,run_id,governance,observed_at,persisted_at)
    SELECT $1,$2,$3,jsonb_build_object('actor',CASE WHEN i%3=0 THEN $4::text ELSE $5::text END,
      'request',CASE WHEN i%2=0 THEN $6::text ELSE 'ffffffff-0000-0000-0000-'||lpad(i::text,12,'0') END,
      'version',1,'rule',14,'outcome',1),$7,$7 FROM generate_series(1,10000) i`,
    [workspace,task,run,actor,id(909),id(508),now]);
  await db.exec('ANALYZE observability.operational_events');
  const parameters=[workspace,task,run,actor,id(0),workspace,26,now];
  const {rows:planRows}=await db.query('EXPLAIN (ANALYZE,BUFFERS,FORMAT JSON) '+sql,parameters);
  const plan=planRows[0]['QUERY PLAN'][0].Plan;
  const nodes=function* (node) { yield node;for(const child of node.Plans??[]) yield* nodes(child); };
  const operations=[...nodes(plan)];
  const scans=operations.filter(node=>node['Relation Name']==='operational_events');
  assert.equal(scans.length,2);
  assert.deepEqual(scans.map(node=>node['Index Name']).sort(),['personal_governance_actor_seek','personal_governance_request_head']);
  assert.ok(scans.every(node=>node['Actual Loops']<=129 && node['Actual Rows']<=1));
  assert.ok(!operations.some(node=>node['Node Type']==='Seq Scan' && node['Relation Name']==='operational_events'));
  console.log('PASS representative 10,000-event indexed query',JSON.stringify(scans.map(node=>({index:node['Index Name'],loops:node['Actual Loops'],rows:node['Actual Rows'],sharedHits:node['Shared Hit Blocks']}))));
  const actor2=id(1010);
  for(let i=101;i<=230;i++)await add(i,{actor:actor2,recipient:id(1011)});
  const bounded=(await db.query(sql,[workspace,task,run,actor2,id(0),workspace,26,now])).rows;
  assert.equal(bounded.length,1);assert.equal(bounded[0].request,null);assert.equal(bounded[0].exhausted,true);
  console.log('PASS exhausted candidate budget discloses neither partial rows nor a suppressed continuation');
} finally { await db.close(); }
