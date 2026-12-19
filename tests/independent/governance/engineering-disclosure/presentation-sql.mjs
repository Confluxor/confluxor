// Execute the production query texts against a disposable PostgreSQL engine with independent data.
import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import {randomUUID} from 'node:crypto';
import {resolve} from 'node:path';
import {pathToFileURL} from 'node:url';
const {PGlite}=await import(pathToFileURL(resolve(process.argv[2])));
const db=new PGlite();
const base=new URL('../../../../src/Confluxor.Persistence.PostgreSql/',import.meta.url);
const presentation=await readFile(new URL('PostgreSqlEngineeringPresentation.cs',base),'utf8');
const scheduling=await readFile(new URL('PostgreSqlSchedulingStorage.cs',base),'utf8');
function query(source,marker,clause="") {
  const pieces=[...source.matchAll(/"""\s*([\s\S]+?)\s*"""/g)].map(match=>match[1]);
  const selected=pieces.filter(sql=>sql.startsWith(marker) && sql.includes(clause));
  assert.equal(selected.length,1,marker);
  return selected[0];
}
const stages=query(presentation,'SELECT job_id FROM orchestration.scheduled_jobs');
const accepted=query(presentation,'SELECT evidence_reference');
const current=query(scheduling,'SELECT current.payload');
const columns=scheduling.match(/const string settlementColumns = "([^"]+)"/)[1];
const settlement=query(scheduling,'SELECT event.* FROM unnest','AND ($2 OR terminal_confirmed').replace('{settlementQuery}',`SELECT ${columns} FROM accounting.settlement_events`);
const root=randomUUID(), foreign=randomUUID(), prefix='v02-stage:'+root.replaceAll('-','');
try {
  await db.exec(`CREATE SCHEMA orchestration; CREATE SCHEMA accounting;
    CREATE TABLE orchestration.scheduled_jobs(job_id uuid PRIMARY KEY, work_reference text COLLATE "C");
    CREATE INDEX children ON orchestration.scheduled_jobs(work_reference);
    CREATE TABLE orchestration.clarification_events(job_id uuid,job_version bigint,payload jsonb,PRIMARY KEY(job_id,job_version));
    CREATE TABLE accounting.settlement_events(event_id uuid PRIMARY KEY,job_id uuid,format_version smallint,terminal_confirmed boolean,observations jsonb,evidence_reference text,recorded_at timestamptz);
    CREATE INDEX settlements ON accounting.settlement_events(job_id,recorded_at,event_id);
    INSERT INTO orchestration.scheduled_jobs SELECT md5(n::text)::uuid,'unrelated:'||n FROM generate_series(1,10000) n;
    INSERT INTO orchestration.clarification_events SELECT md5(n::text)::uuid,1,'{}' FROM generate_series(1,10000) n;`);
  const children=[];
  for(let i=0;i<7;i++) {
    children.push(randomUUID());
    await db.query('INSERT INTO orchestration.scheduled_jobs VALUES($1,$2)',[children[i],prefix+':'+i]);
  }
  await db.exec('ANALYZE');
  const stageParams=[prefix+':',prefix+';',6];
  assert.deepEqual((await db.query(stages,stageParams)).rows.map(row=>row.job_id),children.slice(0,6));
  const plan=await db.query('EXPLAIN (ANALYZE,FORMAT JSON) '+stages,stageParams);
  assert.ok(JSON.stringify(plan.rows).includes('"Index Name":"children"'));
  console.log('PASS scoped stage seek sees the sixth conflicting child using the work-reference index among 10000 unrelated jobs');
  for(const [id,version,tag] of [[root,1,'old'],[root,2,'latest'],[foreign,3,'private']])
    await db.query('INSERT INTO orchestration.clarification_events VALUES($1,$2,$3)',[id,version,JSON.stringify(tag)]);
  assert.deepEqual((await db.query(current,[[root]])).rows.map(row=>JSON.parse(row.payload)),['latest']);
  console.log('PASS the exact job returns only its latest checkpoint and excludes other jobs');
  const receipt='t04-candidate:'+'C'.repeat(64);
  for(const [id,terminal,ref,date] of [[root,false,'t04-candidate:unconfirmed','2025-01-01'],[root,true,receipt,'2025-01-02'],[root,true,'later:observation','2025-01-03'],[foreign,true,'foreign','2025-01-04']])
    await db.query("INSERT INTO accounting.settlement_events VALUES($1,$2,1,$3,'[]',$4,$5)",[randomUUID(),id,terminal,ref,date]);
  assert.deepEqual((await db.query(accepted,[root])).rows.map(row=>row.evidence_reference),[receipt]);
  assert.equal((await db.query(settlement,[[root],false])).rows[0].evidence_reference,receipt);
  assert.equal((await db.query(settlement,[[root],true])).rows[0].evidence_reference,'later:observation');
  console.log('PASS graph exposes latest chronological settlement while candidate exposes its unique confirmed evidence');
  await db.query("INSERT INTO accounting.settlement_events VALUES($1,$2,1,true,'[]',$3,now())",[randomUUID(),root,receipt]);
  assert.equal((await db.query(accepted,[root])).rows.length,2);
  console.log('PASS duplicate terminal candidate evidence is observable for mandatory refusal');
} finally {await db.close();}
