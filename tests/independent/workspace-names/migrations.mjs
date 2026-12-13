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
const namesSource = await readFile(new URL('PostgreSqlWorkspaceNames.cs', pg), 'utf8');
const latest = literal(namesSource, 'using var query = db.Command');
const append = literal(namesSource, 'await RequireOneAsync');
const prior = literal(namesSource, 'using var lookup = db.Command');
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
        const [team, other, deployment, admin, operation] = Array.from({length:5}, () => randomUUID());
        const hash = 'a'.repeat(64);
        const query = (text,params=[]) => db.query(text,params,{rowMode:'array'}).then(result=>result.rows);
        const insert = (ws,rev,op,name) => query(append,[ws,rev,deployment,admin,op,hash,name]);
        check(await query(latest,[[team]]),[]);
        await insert(team,1,operation,'Design');
        await insert(other,1,randomUUID(),'Private');
        check(await query(prior,[team,operation,deployment]),[[admin,1,'Design',hash]]);
        check(await query(prior,[other,operation,deployment]),[]);
        await assert.rejects(insert(team,2,operation,'Changed'),e=>e.code==='23505'); verified++;
        await assert.rejects(insert(team,1,randomUUID(),'Duplicate revision'),e=>e.code==='23505'); verified++;
        await insert(team,2,randomUUID(),'Engineering');
        check(await query(latest,[[team]]),[[team,2,'Engineering',deployment]]);
        check(await query(latest,[[]]),[]);
        check(await query('SELECT revision,display_name FROM orchestration.workspace_name_events WHERE workspace_id=$1 ORDER BY revision',[team]),
            [[1,'Design'],[2,'Engineering']]);
        await assert.rejects(insert(team,3,randomUUID(),' invalid '),e=>e.code==='23514'); verified++;
        await assert.rejects(db.exec('UPDATE orchestration.workspace_name_events SET revision=105'),e=>e.code==='42501'); verified++;
        await assert.rejects(db.exec('DELETE FROM orchestration.workspace_name_events'),e=>e.code==='42501'); verified++;
        await assert.rejects(db.exec('TRUNCATE orchestration.workspace_name_events'),e=>e.code==='42501'); verified++;
        const snapshot=await db.dumpDataDir(); await db.close();
        db=new PGlite({loadDataDir:snapshot,database});
        check(await query(latest,[[team]]),[[team,2,'Engineering',deployment]]);
        console.log(fixture + ' workspace naming SQL and physical snapshot: ' + verified + ' checks passed.');
    } finally { await db.close(); }
}
