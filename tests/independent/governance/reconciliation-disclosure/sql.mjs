import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import {pathToFileURL} from 'node:url';

const {PGlite} = await import(pathToFileURL(process.argv[2]));
const directory = new URL('../../../../src/Confluxor.Persistence.PostgreSql/',import.meta.url);
const source = await readFile(new URL('PostgreSqlReconciliationDisclosure.cs',directory),'utf8');
const statements = [...source.matchAll(/(?:db\.Command|db\.ScalarAsync)\("""\s+([\s\S]*?)\s+"""/g)].map(match=>match[1]);
assert.equal(statements.length,2);
const [pageSql,receiptSql]=statements;
const guid=n=>'00000000-0000-0000-0000-'+String(n).padStart(12,'0');
const [workspace,other]=[guid(500),guid(600)];
const release=7,closed=5,registered=1;
const db=new PGlite();
try {
  await db.exec(`CREATE SCHEMA orchestration; CREATE SCHEMA accounting;
    CREATE TABLE orchestration.scheduled_jobs(job_id uuid PRIMARY KEY,dispatch_id uuid,state smallint,version bigint,reason smallint,governed boolean,lease_expires_at timestamptz,lease_epoch bigint,provider_id text);
    CREATE TABLE accounting.capacity_accounts(account_id uuid PRIMARY KEY,scope smallint,scope_id text,resource_kind smallint);
    CREATE TABLE accounting.resource_reservations(job_id uuid,lease_epoch bigint,account_id uuid,held_amount numeric);
    CREATE TABLE orchestration.clarification_events(job_id uuid,event_kind smallint,payload jsonb);
    CREATE TABLE accounting.settlement_events(event_id uuid PRIMARY KEY,job_id uuid,terminal_confirmed boolean,evidence_reference text)`);
  const add=async(n,w=workspace,membership=1)=>{
    await db.query("INSERT INTO orchestration.scheduled_jobs VALUES($1,$2,$3,7,1,true,'2025-01-01T00:00:00Z',2,'fixture')",[guid(n),guid(n+100),release]);
    await db.query('INSERT INTO orchestration.clarification_events VALUES($1,$2,$3)',[guid(n),registered,JSON.stringify({Inputs:{MembershipRevision:membership,Authority:{Scope:{Workspace:w}}}})]);
  };
  const pageRows=async(after=0,limit=2)=>(await db.query(pageSql,[release,guid(after),registered,[workspace],limit,5,9])).rows;
  const page=async(after=0,limit=2)=>(await pageRows(after,limit)).map(r=>r.job_id);
  await add(4);await add(5);await add(6);await add(2,other);await add(1,workspace,null);
  await db.query("INSERT INTO accounting.capacity_accounts VALUES ($1,0,NULL,5),($2,1,'fixture',5),($3,1,'other',5),($4,1,'fixture',9)",[guid(200),guid(201),guid(202),guid(203)]);
  await db.query('INSERT INTO accounting.resource_reservations VALUES ($1,2,$2,11),($1,2,$3,7),($1,2,$4,99),($1,1,$2,88),($1,2,$5,1)',[guid(4),guid(200),guid(201),guid(202),guid(203)]);
  const [held,unheld]=await pageRows();
  assert.deepEqual([held.global_tokens,held.provider_tokens,held.global_slots,held.provider_slots].map(value=>value===null?null:Number(value)),[11,7,null,1]);
  assert.equal(unheld.provider_tokens,null);
  assert.equal(new Date(held.lease_expires_at).toISOString(),'2025-01-01T00:00:00.000Z');
  const original=await page();
  assert.deepEqual(original,[guid(4),guid(5)]);
  console.log('PASS case page requires exact registered workspace, membership-backed binding and ordered limit');
  await add(3);assert.deepEqual(await page(),[guid(3),guid(4)]);
  console.log('PASS newly admitted lower job invalidates a full earlier page');
  assert.deepEqual(await page(4),[guid(5),guid(6)]);
  console.log('PASS independent case cursor remains exclusive');
  await db.query('UPDATE orchestration.scheduled_jobs SET state=$2 WHERE job_id=$1',[guid(4),closed]);
  assert.deepEqual(await page(),[guid(3),guid(5)]);
  console.log('PASS case removal shifts page even when another former row survives');
  const dispatch=guid(104),reference='resolution:'+dispatch.replaceAll('-','')+':7:';
  const params=[guid(4),dispatch,closed,reference,registered,[workspace]];
  const receipt=async(changes={})=>(await db.query(receiptSql,params.map((v,i)=>changes[i]??v))).rows[0].exists;
  assert.equal(await receipt(),false);
  console.log('PASS unrecorded receipt cannot release a terminal response');
  await db.query('INSERT INTO accounting.settlement_events VALUES($1,$2,true,$3)',[dispatch,guid(4),reference+guid(9).replaceAll('-','')]);
  assert.equal(await receipt(),true);
  console.log('PASS exact committed dispatch and original version permit the terminal receipt');
  for (const [label,change] of [['foreign workspace',{5:[other]}],['different job',{0:guid(5)}],
      ['different dispatch',{1:guid(105)}],['different state',{2:release}],['different version',{3:reference.replace(':7:',':8:')}]]){
    assert.equal(await receipt(change),false);console.log('PASS terminal response withheld for '+label);
  }
  await db.query('UPDATE accounting.settlement_events SET terminal_confirmed=false WHERE event_id=$1',[dispatch]);
  assert.equal(await receipt(),false);
  console.log('PASS uncertain settlement cannot authorize receipt disclosure');
} finally {await db.close();}
