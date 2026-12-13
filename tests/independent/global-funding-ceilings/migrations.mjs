import assert from 'node:assert/strict';
import {verifiedMigrationInventory} from '../persistence/migration-inventory.mjs';
import {readFile, readdir} from 'node:fs/promises';
import {randomUUID} from 'node:crypto';
import {pathToFileURL} from 'node:url';
const {PGlite} = await import(pathToFileURL(process.argv[2]));
const migrations = new URL('../../../src/Confluxor.Persistence.PostgreSql/Migrations/', import.meta.url);
const sql = new URL('../../Orchestrix.Persistence.PostgreSql/Migrations/Sql/', migrations);
const pg = new URL('../',migrations);
const history = await readFile(new URL('MigrationHistorySql.cs', migrations),'utf8');
const wake = await readFile(new URL('PostgreSqlFundingWake.cs',pg),'utf8');
const finance = await readFile(new URL('PostgreSqlGlobalCeilings.cs',pg),'utf8');
const append=literal(wake,'const string AppendWake');
const next=literal(wake,'const string NextWake');
const page=literal(wake,'using var page');
const fundingRead=literal(await readFile(new URL('PostgreSqlGlobalFunding.cs',pg),'utf8'),'using var command');
const insert=literal(finance,'await RequireOneAsync');

function literal(source, marker) {const pos=source.indexOf(marker); assert(pos>=0); return source.slice(pos).match(/"""\s*([\s\S]*?)\s*"""/)[1];}
const metadata = 'orchestrix:portable-v1:migration-metadata', table = 'orchestrix:portable-v1:schema-migrations';
const bootstrap = literal(history,'const string BootstrapSchema')+metadata+literal(history,'const string BootstrapTable')+table+"';";
for (const portable of [false,true]) {
    const fixture = portable ? 'portable' : 'legacy';
    const owner = portable ? 'fixture_owner' : 'orchestrator_test_owner';
    const runtime = portable ? 'fixture_runtime' : 'orchestrator_test';
    const database = portable ? 'template1' : 'engineering_orchestrator_test';
    let db = new PGlite();
    let verified=0;
    const check=(actual,expected)=>{assert.deepEqual(actual,expected);verified++;};
    try {
        await db.exec(`CREATE ROLE ${owner} NOLOGIN NOINHERIT; CREATE ROLE ${runtime} LOGIN NOINHERIT CONNECTION LIMIT 10;`);
        if(!portable) {
            await db.exec(`CREATE DATABASE ${database} OWNER ${owner}`);
            const seed=await db.dumpDataDir(); await db.close(); db=new PGlite({loadDataDir:seed,database});
        } else {
            await db.exec(`CREATE ROLE fixture_migrator LOGIN NOINHERIT CONNECTION LIMIT 3;
                GRANT ${owner} TO fixture_migrator WITH ADMIN FALSE, INHERIT FALSE, SET TRUE;
                ALTER DATABASE template1 IS_TEMPLATE false; ALTER DATABASE template1 OWNER TO ${owner};`);
        }
        await db.exec(`SET ROLE ${owner}; REVOKE ALL ON DATABASE ${database} FROM PUBLIC; GRANT CONNECT ON DATABASE ${database} TO ${runtime};
            REVOKE ALL ON SCHEMA public FROM PUBLIC; SET search_path=pg_catalog,pg_temp;`);
        if(portable){await db.exec('GRANT CONNECT ON DATABASE template1 TO fixture_migrator');await db.exec(bootstrap);}
        const names=(await readdir(sql)).filter(n=>portable===n.startsWith('portable.')).sort((a,b)=>parseInt(a.replace('portable.',''))-parseInt(b.replace('portable.','')));
        for(const name of names) await db.transaction(async tx=>{await tx.query("SELECT set_config('orchestrix.runtime_role',$1,true)",[runtime]);await tx.exec(await readFile(new URL(name,sql),'utf8'));});
        check(await verifiedMigrationInventory(migrations, names, portable), true);
        await db.exec(`RESET ROLE; SET ROLE ${runtime}`);
        const acc=randomUUID(),op=randomUUID(),deployment=randomUUID(),actor=randomUUID(),task=randomUUID();
        const query=(text, params=[])=>db.query(text,params,{rowMode:'array'}).then(r=>r.rows);
        const zero='00000000-0000-0000-0000-000000000000';
        await db.query("INSERT INTO accounting.capacity_accounts(account_id,scope,resource_kind,currency,capacity,initial_consumed,consumed,reserved) VALUES($1,0,0,'USD',100,2,2,3)",[acc]);
        await db.query(insert,[acc,1,deployment,actor,op,'25.000001']);
        await db.query(append,[0,null,op,zero]);
        const actual=await query("SELECT capacity::text,consumed::text,reserved::text,ceiling::text FROM accounting.capacity_accounts JOIN accounting.global_funding_ceilings USING(account_id)");
        const projected=await query(fundingRead,[0,zero,0,1,2,3,101]);
        check(projected.map(r=>[r[0],String(r[4]),String(r[9]),Number(r[10]),r[11]]),[[acc,'25.000001','100',1,deployment]]);
        check(actual,[['100','2','3','25.000001']]);
        await assert.rejects(db.query(insert,[acc,2,deployment,actor,op,'27']),e=>e.code==='23505');verified++;
        await assert.rejects(db.exec("UPDATE accounting.global_funding_ceilings SET ceiling=99"),e=>e.code==='42501');verified++;
        await db.query("INSERT INTO orchestration.tasks(task_key,task_id,registered_at) VALUES ($1,'test',clock_timestamp())",[task]);
        await db.query(`INSERT INTO orchestration.scheduled_jobs(job_id,task_key,provider_id,work_reference,work_version,format_version,funding,resource_bounds,
            requested_eligible_at,priority,maximum_claims,enqueued_at,eligible_at,state,claims,version,terminal_confirmed,reason)
            SELECT gen_random_uuid(),$1,'fixture','test','v1',1,CASE WHEN n>130 THEN 2 ELSE 3 END,'[]'::jsonb,clock_timestamp(),0,3,clock_timestamp(),null,1,0,1,false,4 FROM generate_series(1,132) n`,[task]);
        let after=zero; const advanced=[];
        const before=await query(next);
        check(before.map(r=>r.slice(1)),[[op,zero,0]]);
        for(const expected of [64,64,2]){
            const selected=(await query(page,[3,new Date(),after])).flat();
            check(selected.length,expected);
            after=selected.at(-1);
            const step=async tx=>{
                await tx.query('UPDATE orchestration.scheduled_jobs SET eligible_at=clock_timestamp(),version=version+1 WHERE job_id=ANY($1::uuid[])',[selected]);
                await tx.query(append,[expected===64?1:2,before[0][0],op,after]);
            };
            if(!advanced.length){
                await assert.rejects(db.transaction(async tx=>{await step(tx); throw Error('interrupted');}),/interrupted/);verified++;
                check(await query(next),before);
                check(await query('SELECT count(*)::int FROM orchestration.scheduled_jobs WHERE eligible_at IS NOT NULL'),[[0]]);
            }
            await db.transaction(step);
            advanced.push(...selected);
            if(advanced.length===64){
                const image=await db.dumpDataDir();await db.close();db=new PGlite({loadDataDir:image,database});
                await db.exec(`SET ROLE ${runtime}`);
                check((await query(next))[0][2],after);
            }
        }
        check(new Set(advanced).size,130);
        check(await query(next),[]);
        check(await query('SELECT funding,count(*)::int FROM orchestration.scheduled_jobs WHERE eligible_at IS NULL GROUP BY funding'),[[2,2]]);
        await assert.rejects(db.exec('DELETE FROM accounting.funding_wake_progress'),e=>e.code==='42501');verified++;
        const second=randomUUID();await db.query(insert,[acc,2,deployment,actor,second,26]);await db.query(append,[0,null,second,zero]);
        check((await query(next))[0].slice(1),[second,zero,0]);
        console.log(`${fixture} financial SQL and restart: ${verified} passed.`);
    } finally {await db.close();}
}
