// Apply actual migration resources and verify that expiring the operational row preserves archive custody.
import assert from 'node:assert/strict';
import { readFile, readdir } from 'node:fs/promises';
import { pathToFileURL } from 'node:url';
const {PGlite}=await import(pathToFileURL(process.argv[2]));
const dir=new URL('../../../src/Confluxor.Persistence.PostgreSql/Migrations/',import.meta.url);
const files=new URL('../../Orchestrix.Persistence.PostgreSql/Migrations/Sql/',dir);
const literal=(s,marker)=>s.slice(s.indexOf(marker)).match(/"""\s*([\s\S]*?)\s*"""/)[1];
const history=await readFile(new URL('MigrationHistorySql.cs',dir),'utf8');
const metadata='orchestrix:portable-v1:migration-metadata',table='orchestrix:portable-v1:schema-migrations';
const bootstrap=literal(history,'const string BootstrapSchema')+metadata+literal(history,'const string BootstrapTable')+table+"';";
const read=literal(await readFile(new URL('../PostgreSqlPersonalGovernance.cs',dir),'utf8'),'using var command');
for(const portable of [false,true]){
  const owner=portable?'fixture_owner':'orchestrator_test_owner';
  const runtime=portable?'fixture_runtime':'orchestrator_test';
  const database=portable?'template1':'engineering_orchestrator_test';
  let db=new PGlite();
  try {
    await db.exec(`CREATE ROLE ${owner} NOLOGIN NOINHERIT; CREATE ROLE ${runtime} LOGIN NOINHERIT CONNECTION LIMIT 10`);
    if(portable) await db.exec(`CREATE ROLE fixture_migrator LOGIN NOINHERIT CONNECTION LIMIT 3;
      GRANT ${owner} TO fixture_migrator WITH ADMIN FALSE,INHERIT FALSE,SET TRUE;
      ALTER DATABASE template1 IS_TEMPLATE false;ALTER DATABASE template1 OWNER TO ${owner}`);
    else{
      await db.exec(`CREATE DATABASE ${database} OWNER ${owner}`);
      const seed=await db.dumpDataDir();await db.close();db=new PGlite({loadDataDir:seed,database});
    }
    await db.exec(`SET ROLE ${owner}; REVOKE ALL ON DATABASE ${database} FROM PUBLIC;
      GRANT CONNECT ON DATABASE ${database} TO ${runtime}; REVOKE ALL ON SCHEMA public FROM PUBLIC;
      SET search_path=pg_catalog,pg_temp`);
    if(portable){await db.exec('GRANT CONNECT ON DATABASE template1 TO fixture_migrator');await db.exec(bootstrap);}
    const number=name=>parseInt(name.replace('portable.',''));
    const names=(await readdir(files)).filter(n=>n.startsWith('portable.')===portable).sort((a,b)=>number(a)-number(b));
    for(const name of names)await db.transaction(async tx=>{
      await tx.query("SELECT set_config('orchestrix.runtime_role',$1,true)",[runtime]);await tx.exec(await readFile(new URL(name,files),'utf8'));
    });
    const [workspace,task,run,actor,request]=[1,2,3,4,5].map(n=>'00000000-0000-0000-0000-'+String(n).padStart(12,'0'));
    await db.query('INSERT INTO observability.operational_streams(workspace_id,last_sequence) VALUES ($1,1)',[workspace]);
    await db.query(`INSERT INTO observability.operational_events(workspace_id,sequence,schema_version,kind,task_id,run_id,observed_at,governance)
      VALUES ($1,1,1,'clarification',$2,$3,clock_timestamp(),$4)`,[workspace,task,run,JSON.stringify({actor,request,rule:1,outcome:1,version:1})]);
    const parameters=[workspace,task,run,actor,'00000000-0000-0000-0000-000000000000',workspace,26,'2090-01-01T00:00:00Z'];
    assert.equal((await db.query(read,parameters)).rows[0].request,request);
    await db.query('DELETE FROM observability.operational_events WHERE workspace_id=$1 AND sequence=1',[workspace]);
    const result=await db.query(read,parameters);
    assert.equal(result.rows.length,1);assert.equal(result.rows[0].request,null);assert.equal(result.rows[0].exhausted,false);
    assert.equal((await db.query("SELECT governance->>'request' AS request FROM observability.governance_archive WHERE workspace_id=$1 AND sequence=1",[workspace])).rows[0].request,request);
    await db.exec(`RESET ROLE;SET ROLE ${runtime}`);
    await assert.rejects(db.query('SELECT governance FROM observability.governance_archive'),err=>err.code==='42501');
    console.log('PASS '+(portable?'portable':'legacy')+' actual migrated archive trigger, hot-window expiry, independent retention and runtime custody');
  }finally{await db.close();}
}
