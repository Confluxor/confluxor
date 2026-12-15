import assert from 'node:assert/strict';
import {verifiedMigrationInventory} from '../persistence/migration-inventory.mjs';
import {readFile, readdir} from 'node:fs/promises';
import {randomUUID} from 'node:crypto';
import {pathToFileURL} from 'node:url';
const {PGlite} = await import(pathToFileURL(process.argv[2]));
const migrations = new URL('../../../src/Confluxor.Persistence.PostgreSql/Migrations/', import.meta.url);
const sql = new URL('../../Orchestrix.Persistence.PostgreSql/Migrations/Sql/', migrations);
const pg = new URL('../',migrations);
const membershipSource=await readFile(new URL('PostgreSqlWorkspaceMembership.cs',pg),'utf8');
const disclosureSource=await readFile(new URL('PostgreSqlDirectoryDisclosure.cs',pg),'utf8');
const directorySql=literal(membershipSource,'private static async Task<ImmutableArray<WorkspaceMembership>> ReadDirectoryPageAsync');
const personalSql=literal(disclosureSource,'private static async Task<(Guid Workspace, Guid Owner, string Name)?> ReadVisiblePersonalAsync');
const history = await readFile(new URL('MigrationHistorySql.cs', migrations),'utf8');
const boundary = await readFile(new URL('PortableBoundarySql.cs', migrations),'utf8');
function literal(source, marker) {const pos=source.indexOf(marker); assert(pos>=0); return source.slice(pos).match(/"""\s*([\s\S]*?)\s*"""/)[1];}
const metadata = 'orchestrix:portable-v1:migration-metadata', table = 'orchestrix:portable-v1:schema-migrations';
const bootstrap = literal(history,'const string BootstrapSchema')+metadata+literal(history,'const string BootstrapTable')+table+"';";
function bindSenderAuthorityConstants(sql, source) {
    const names = ['SenderAuthoritySignature', 'MeteredSenderAuthoritySignature', 'MeteredSenderAuthorityBody',
        'SenderAuthorityStandaloneBody', 'SenderAuthorityEngineeringBody', 'SenderAuthorityScalarBody'];
    for (const name of names) {
        const match = source.match(new RegExp('const string ' + name + ' = "([^"]+)";'));
        assert(match, 'Missing production portable boundary constant ' + name);
        sql = sql.replaceAll('{{' + name + '}}', match[1]);
    }
    assert(!sql.includes('{{'), 'Unresolved production portable boundary interpolation');
    return sql;
}
const checkSchema=bindSenderAuthorityConstants(literal(boundary,'static string Schema').replaceAll('{{MigrationHistorySql.PortableMarker}}',metadata).replaceAll('{{MigrationHistorySql.PortableTableMarker}}',table), boundary);
async function scalar(db, statement, params=[]) {return (await db.query(statement, params, {rowMode:'array'})).rows[0][0];}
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
        if (portable) {
            // PGlite reserves catalog inspection to the fixture login. The query evaluates
            // the separately bound runtime role's ownership and effective permissions.
            await db.exec('RESET ROLE');
            const release = [owner,runtime,...Array(20).fill(true)];
            check(await scalar(db,checkSchema,release),true);
            for (const change of [
                'ALTER TABLE orchestration.personal_workspace DROP CONSTRAINT personal_workspace_singleton_check',
                'ALTER TABLE orchestration.personal_workspace ADD COLUMN unwanted text',
                'ALTER TABLE orchestration.bootstrap_owner_fence DROP CONSTRAINT bootstrap_owner_fence_check',
                'GRANT UPDATE ON orchestration.bootstrap_owner_fence TO fixture_runtime',
                'ALTER TABLE orchestration.bootstrap_owner_fence ADD COLUMN unrelated text',
                'GRANT UPDATE ON orchestration.personal_workspace TO fixture_runtime',
                'CREATE TABLE orchestration.unregistered_table(id uuid)',
                'DROP INDEX orchestration.membership_directory_by_principal; CREATE INDEX membership_directory_by_principal ON orchestration.workspace_membership_events(workspace_id,principal_id,revision DESC)'
            ]) {
                await db.exec('BEGIN');
                try {
                    await db.exec(change);
                    check(await scalar(db,checkSchema,release),false);
                } finally {await db.exec('ROLLBACK');}
            }
        }
        check(await scalar(db,"SELECT has_table_privilege($1,'orchestration.personal_workspace','SELECT') AND has_table_privilege($1,'orchestration.personal_workspace','INSERT') AND NOT has_table_privilege($1,'orchestration.personal_workspace','UPDATE,DELETE,TRUNCATE,TRIGGER,REFERENCES')",[runtime]),true);
        const ws=randomUUID(),actor=randomUUID(),operation=randomUUID(),receipt=randomUUID();
        const insert="INSERT INTO orchestration.personal_workspace VALUES(true,$1,$2,1,$3,$4,'Personal workspace')";
        const args=[ws,actor,operation,receipt];
        await db.exec(`RESET ROLE; SET ROLE ${runtime}`);
        await assert.rejects(db.query(insert,args),e=>e.code==='23503');verified++;
        const member="INSERT INTO orchestration.workspace_membership_events VALUES($1,$2,1,1,1,NULL,clock_timestamp())";
        await assert.rejects(db.transaction(async tx=>{await tx.query(member,[ws,actor]);await tx.query(insert,args);throw Error('interrupted');}),/interrupted/);verified++;
        check(await scalar(db,'SELECT count(*)::int FROM orchestration.workspace_membership_events'),0);
        await db.transaction(async tx=>{await tx.query(member,[ws,actor]);await tx.query(insert,args);});
        await assert.rejects(db.query(insert,[ws,actor,randomUUID(),randomUUID()]),e=>e.code==='23505');verified++;
        await assert.rejects(db.exec('DELETE FROM orchestration.personal_workspace'),e=>e.code==='42501');verified++;
        if (process.argv.includes('--member-history')) {
            const {verifyHistoryCheckpoint} = await import('./member-pages.mjs');
            await verifyHistoryCheckpoint(db,new URL('PostgreSqlWorkspaceResponseDelivery.cs',pg),fixture);
        }
        if (process.argv.includes('--member-pages')) {
            const {verifyMemberPage} = await import('./member-pages.mjs');
            await verifyMemberPage(db,new URL('PostgreSqlWorkspaceMembership.cs',pg),fixture);
        }
        await db.exec('BEGIN');
        try {
            const foreign = randomUUID(), stranger=randomUUID(), guest=randomUUID();
            await db.query(member,[foreign,stranger]);
            const update = 'INSERT INTO orchestration.workspace_membership_events VALUES($1,$2,$3,0,$4,$5,clock_timestamp())';
            await db.query(update,[ws,guest,1,0,actor]);
            const rows=async (q,params)=>(await db.query(q,params,{rowMode:'array'})).rows;
            const dir=id=>rows(directorySql,[id,'00000000-0000-0000-0000-000000000000',1,0,101]);
            const personal=(id,ids)=>rows(personalSql,[id,ids,1]);
            const firstPage=await dir(actor);
            check(firstPage.length,1);
            check(firstPage[0][0],ws);
            check(await personal(actor,[]),[[ws,actor,'Personal workspace']]);
            check(await personal(stranger,[ws]),[]);
            check((await dir(guest)).map(row=>[row[0],row[3]]),[[ws,0]]);
            check(await personal(guest,[ws]),[]);
            await db.query(update,[ws,guest,2,1,actor]);
            check(await personal(guest,[ws]),[[ws,actor,'Personal workspace']]);
            check(await personal(guest,[]),[]);
            const newlyVisible = '00000000-0000-0000-0000-000000000001';
            await db.query(member,[newlyVisible,actor]);
            const firstId = await rows(directorySql,[actor,'00000000-0000-0000-0000-000000000000',1,0,1]);
            check(firstId.map(row=>row[0]),[newlyVisible]);
            check((await dir(actor)).map(row=>row[0]),[newlyVisible,ws]);
            await db.query(update,[ws,actor,2,2,actor]);
            check((await dir(actor)).map(row=>row[0]),[newlyVisible]);
            check(await personal(actor,[newlyVisible]),[]);
            check(await personal(actor,[ws]),[]);
        } finally {await db.exec('ROLLBACK');}
        const ownerSource=await readFile(new URL('PostgreSqlOwnerBootstrapFence.cs',pg),'utf8');
        const fenceMatches=literal(ownerSource,'private static async Task<bool> OwnerFenceCurrentAsync');
        const putFence=literal(ownerSource,'await RequireOneAsync(db,');
        const oldReceipt=randomUUID(), newReceipt=randomUUID(), sha='4'.repeat(64);
        const current=(id)=>scalar(db,fenceMatches,[actor,id]);
        await db.query(putFence,[1,actor,oldReceipt,null,sha,sha]);
        check(await current(oldReceipt),true);
        await assert.rejects(db.query(putFence,[2,actor,newReceipt,randomUUID(),sha,sha]),e=>e.code==='23503');verified++;
        await assert.rejects(db.transaction(async tx=>{
            await tx.query(putFence,[2,actor,newReceipt,oldReceipt,sha,sha]);
            throw Error('lost before commit');
        }),/lost before commit/);verified++;
        check(await current(oldReceipt),true);
        await db.query(putFence,[2,actor,newReceipt,oldReceipt,sha,sha]);
        check(await current(oldReceipt),false);
        check(await current(newReceipt),true);
        await assert.rejects(db.query('DELETE FROM orchestration.bootstrap_owner_fence WHERE receipt_id=$1',[newReceipt]),e=>e.code==='42501');verified++;
        const beforeFence=(await db.query('SELECT * FROM orchestration.bootstrap_owner_fence ORDER BY revision',[],{rowMode:'array'})).rows;
        const verifyRows='SELECT workspace_id,owner_id,operation_id,receipt_id,display_name FROM orchestration.personal_workspace';
        const original=(await db.query(verifyRows,[],{rowMode:'array'})).rows;
        check(original,[[...args,'Personal workspace']]);
        const snapshot=await db.dumpDataDir(); await db.close(); db=new PGlite({loadDataDir:snapshot,database});
        check((await db.query(verifyRows,[],{rowMode:'array'})).rows,original);
        check((await db.query('SELECT * FROM orchestration.bootstrap_owner_fence ORDER BY revision',[],{rowMode:'array'})).rows,beforeFence);
        console.log(`${fixture} personal workspace SQL and physical snapshot: ${verified} checks passed.`);
    } finally {await db.close();}
}
