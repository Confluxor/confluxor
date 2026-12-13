// Run the shipped SQL against synthetic jobs and independently attributed reconciliation events.
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {pathToFileURL} from 'node:url';
const {PGlite}=await import(pathToFileURL(process.argv[2]));
const src=file=>readFileSync(new URL('../../../src/Confluxor.Persistence.PostgreSql/'+file,import.meta.url),'utf8');
const sql=src('PostgreSqlPersonalRunCases.cs').match(/db\.Command\("""\s+([\s\S]*?)\s+"""/)[1];
const db=new PGlite();
const id=n=>'10000000-0000-0000-0000-'+String(n).padStart(12,'0');
const [workspace,task,run,actor]=[1,2,3,4].map(id);
const prefix='v02-stage:'+run.replaceAll('-','');
const args=[run,prefix+':',prefix+';',workspace,task,7,actor,workspace,'14','4',4];
const read=async()=> (await db.query(sql,args)).rows;
await db.exec(`CREATE SCHEMA orchestration; CREATE SCHEMA observability;
  CREATE TABLE orchestration.scheduled_jobs(job_id uuid PRIMARY KEY,dispatch_id uuid,version bigint,state smallint,reason smallint,
    governed bool,work_reference text COLLATE "C" NOT NULL);
  CREATE INDEX scheduled_jobs_work_reference ON orchestration.scheduled_jobs(work_reference);
  CREATE TABLE observability.operational_events(workspace_id uuid,task_id uuid,run_id uuid,job_id uuid,dispatch_id uuid,
    governance jsonb,observed_at timestamptz,kind text,state smallint,sequence bigserial);`);
await db.exec(src('../Orchestrix.Persistence.PostgreSql/Migrations/Sql/28__personal_governance_seek.sql'));
async function job(n,flags={}) {
  const j=id(n),dispatch=id(n+1000);
  await db.query('INSERT INTO orchestration.scheduled_jobs VALUES ($1,$2,17,$3,10,$4,$5)',
    [j,dispatch,flags.state??4,flags.governed??true,flags.reference??(j===run?'top':prefix+':stage'+n)]);
  return {j,dispatch};
}
async function evidence(n,change={},columns={}) {
  const dispatch=id(n+1000);
  await db.query('INSERT INTO observability.operational_events VALUES($1,$2,$3,$4,$5,$6,now(),$7,$8,DEFAULT)',
    [columns.workspace??workspace,columns.task??task,columns.run??run,columns.job??id(n),columns.dispatch??dispatch,
      {version:1,actor,request:dispatch,rule:14,outcome:4,...change},columns.kind??'security-decision',columns.state??7]);
}
try {
  assert.equal((await read())[0].job_id,null);
  await job(3);await evidence(3);await job(5);await evidence(5,{recipient:actor});
  for(const [n,change,columns,flags] of [
    [6,{actor:id(20)}],[7,{recipient:id(20)}],[8,{workspace:id(20)}],[9,{deployment:id(20)}],
    [10,{privilegedEffect:'operator'}],[11,{rule:1}],[12,{outcome:1}],[13,{version:2}],
    [14,{}, {workspace:id(90)}],[15,{}, {task:id(90)}],[16,{}, {run:id(90)}],
    [17,{}, {job:id(90)}],[18,{}, {dispatch:id(90)}],[19,{request:id(90)}],
    [20,{}, {kind:'settlement'}],[21,{}, {state:1}],[22,{}, {},{governed:false}],
    [23,{}, {},{state:5}],[24,{}, {},{reference:'v02-stage:unrelated:stage1'}]]) {
    await job(n,flags);await evidence(n,change,columns);
  }
  await job(25);
  const original=await read();
  assert.deepEqual(original.map(row=>[row.job_id,row.dispatch_id,row.version,row.reason,row.exhausted]),
    [3,5].map(n=>[id(n),id(n+1000),17,10,false]));
  console.log('PASS root and child jointly require current governed case and exact independently attributed evidence');
  await db.query('UPDATE orchestration.scheduled_jobs SET state=5 WHERE job_id=$1',[id(3)]);
  await evidence(25);
  assert.deepEqual((await read()).map(row=>row.job_id),[id(5),id(25)]);
  console.log('PASS settlement removes a case and a newly witnessed child changes the final snapshot');
  // Representative unrelated product history must not enter the per-run scan.
  await db.exec(`INSERT INTO orchestration.scheduled_jobs SELECT md5(i::text)::uuid,NULL,1,5,0,true,'other:'||i
    FROM generate_series(1,10000) i;
    INSERT INTO observability.operational_events SELECT md5(i::text)::uuid,md5(i::text)::uuid,md5(i::text)::uuid,NULL,NULL,
    jsonb_build_object('request',md5(i::text)::uuid,'actor','other'),now(),'security-decision',7,nextval('observability.operational_events_sequence_seq') FROM generate_series(1,10000) i`);
  await db.exec('ANALYZE orchestration.scheduled_jobs; ANALYZE observability.operational_events');
  const plan=(await db.query('EXPLAIN (ANALYZE,BUFFERS,FORMAT JSON) '+sql,args)).rows[0]['QUERY PLAN'][0].Plan;
  const nodes=function*(n){yield n;for(const child of n.Plans??[])yield* nodes(child);};
  const scans=[...nodes(plan)].filter(n=>['scheduled_jobs','operational_events'].includes(n['Relation Name']));
  assert.ok(scans.some(n=>n['Index Name']==='scheduled_jobs_work_reference'));
  assert.ok(scans.filter(n=>n['Relation Name']==='operational_events').every(n=>n['Index Name']?.startsWith('personal_governance_')));
  assert.ok(scans.every(n=>n['Node Type']!=='Seq Scan' && n['Actual Rows']<=65));
  console.log('PASS bounded indexed planning against 10000 unrelated jobs and events',JSON.stringify(scans.map(n=>[n['Index Name'],n['Actual Rows'],n['Actual Loops']])));
  for(let n=26;n<=90;n++)await job(n);
  const saturated=await read();
  assert.ok(saturated.length>0 && saturated.every(row=>row.exhausted===true));
  console.log('PASS over-capacity run identifies exhausted budget for whole-response refusal');
} finally {await db.close();}
