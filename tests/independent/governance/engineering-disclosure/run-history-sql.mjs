import assert from 'node:assert/strict';
import {randomUUID} from 'node:crypto';
import {readFile} from 'node:fs/promises';
import {resolve} from 'node:path';
import {pathToFileURL} from 'node:url';

const {PGlite}=await import(pathToFileURL(resolve(process.argv[2])));
const source=await readFile(new URL('../../../../src/Orchestrix.Persistence.PostgreSql/PostgreSqlRunPresentation.cs',import.meta.url),'utf8');
const history=source.match(/db\.Command\("""\s*(SELECT event_id,[\s\S]*?)\s*"""/)[1];
const head=source.match(/db\.Command\("(SELECT job_version FROM [^"]+)"/)[1];
const db=new PGlite();
const run=randomUUID(),other=randomUUID(),actor=randomUUID();
try {
  await db.exec(`CREATE SCHEMA orchestration;
    CREATE TABLE orchestration.clarification_events(event_id uuid PRIMARY KEY,job_id uuid,job_version bigint,
      event_kind smallint,payload jsonb,UNIQUE(job_id,job_version));
    INSERT INTO orchestration.clarification_events SELECT md5(n::text)::uuid,md5(n::text)::uuid,1,0,'{}'
      FROM generate_series(1,10000)n;`);
  const add=async(job,version,user)=>{
    const id=randomUUID(), data={RecordedAt:'2026-12-09T00:01:00Z',Actor:user,Inputs:{Authority:{Scope:{Revision:'rev-'+version}},
      Evidence:[{Key:'private-not-disclosed'}]}};
    await db.query('INSERT INTO orchestration.clarification_events VALUES($1,$2,$3,1,$4)',[id,job,version,data]);
    return id;
  };
  const recent=await add(run,5,actor),first=await add(run,1,null),foreign=await add(other,10,actor);
  await db.exec('ANALYZE');
  const result=await db.query(history,[run,0,4097,174762],{rowMode:'array'});
  assert.deepEqual(result.rows.map(row=>[row[0],row[1],row[4],row[5]]),[[first,1,null,'rev-1'],[recent,5,actor,'rev-5']]);
  assert.ok(result.rows.every(row=>row.length===7));
  assert.ok(!JSON.stringify(result.rows).includes(foreign) && !JSON.stringify(result.rows).includes('private-not-disclosed'));
  console.log('PASS scoped run history returns six ordered metadata fields and retains null historical actor');
  const plan=await db.query('EXPLAIN (ANALYZE,FORMAT JSON) '+head,[run]);
  assert.ok(JSON.stringify(plan.rows).includes('clarification_events_job_id_job_version_key'));
  assert.equal((await db.query(head,[run])).rows[0].job_version,5);
  await add(other,11,actor);
  assert.equal((await db.query(head,[run])).rows[0].job_version,5);
  console.log('PASS indexed history checkpoint is independent of 10000 other jobs and unrelated appends');
  await add(run,6,actor);
  assert.equal((await db.query(head,[run])).rows[0].job_version,6);
  console.log('PASS same-run append changes the exact history checkpoint used at handoff');
  const longRun=randomUUID();
  await db.query(`INSERT INTO orchestration.clarification_events
    SELECT md5('run-history-'||n)::uuid,$1,n,1,jsonb_build_object('RecordedAt','2026-12-09T00:00:00Z',
    'Inputs',jsonb_build_object('Authority',jsonb_build_object('Scope',jsonb_build_object('Revision','rev'))))
    FROM generate_series(1,12000) n`,[longRun]);
  await db.exec('ANALYZE');
  const sentinel=await db.query(history,[longRun,0,4097,174762],{rowMode:'array'});
  assert.equal(sentinel.rows.length,4097);
  assert.equal(sentinel.rows.at(-1)[1],4097);
  const page=await db.query(history,[longRun,11900,100,174762],{rowMode:'array'});
  assert.deepEqual(page.rows.map(row=>row[1]),Array.from({length:100},(_,i)=>11901+i));
  const latePlan=await db.query('EXPLAIN (ANALYZE,FORMAT JSON) '+history,[longRun,11900,100,174762]);
  assert.ok(JSON.stringify(latePlan.rows).includes('clarification_events_job_id_job_version_key'));
  console.log('PASS a 12000-event run stops at one unpaged overflow sentinel and seeks its final hundred rows without scanning preceding history');
  const huge=randomUUID();
  await db.query(`INSERT INTO orchestration.clarification_events VALUES($1,$2,1,0,
    jsonb_build_object('RecordedAt','2026-12-09T00:00:00Z','Inputs',jsonb_build_object('Authority',
    jsonb_build_object('Scope',jsonb_build_object('Revision',repeat('x',800000))))))`,[randomUUID(),huge]);
  const refused=await db.query(history,[huge,0,101,174762],{rowMode:'array'});
  assert.equal(refused.rows[0][5],null);assert.equal(refused.rows[0][6],800000);
  console.log('PASS oversized revision returns only its refusal marker and byte count before entering application memory');
} finally {await db.close();}
