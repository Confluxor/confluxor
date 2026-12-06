// Compare runtime access, exact rows and PostgreSQL's chosen access paths on both migration lineages.
// Arguments after the module path optionally select the two source files when testing stacked candidates.
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdtemp, readFile, readdir, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

const [modulePath, stageSource = 'src/Orchestrix.Persistence.PostgreSql/PostgreSqlEngineeringSchedulingReads.cs',
    enqueueSource = 'src/Orchestrix.Persistence.PostgreSql/PostgreSqlSchedulingMutations.cs'] = process.argv.slice(2);
assert(modulePath, 'Supply the installed PostgreSQL 17.5 PGlite ESM path');
const { PGlite } = await import(pathToFileURL(resolve(modulePath)));
const directory = 'src/Orchestrix.Persistence.PostgreSql/Migrations/Sql';
async function sqlFrom(path, prefix) {
    const source = await readFile(path, 'utf8');
    const candidates = [...source.matchAll(/"""\s*([\s\S]*?)\s*"""/g)].map(m => m[1].trim());
    const matches = candidates.filter(s => s.startsWith(prefix));
    assert.equal(matches.length, 1, 'Missing or ambiguous statement in ' + path);
    return matches[0];
}
const stage = await sqlFrom(stageSource, 'SELECT job_id,work_reference FROM orchestration.scheduled_jobs');
const enqueue = await sqlFrom(enqueueSource, 'WITH registration_jobs AS');
const explain = async (db, sql, params) =>
    (await db.query('EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON) ' + sql, params)).rows[0]['QUERY PLAN'][0].Plan;
function nodes(plan) { return [plan, ...(plan.Plans ?? []).flatMap(nodes)]; }

async function privileges(db, role) {
    const app = "n.nspname IN ('orchestration','accounting','observability')";
    // Compare effective grants, including column-only runtime updates, across the two schema-only upgrades.
    const sql = `SELECT 'schema' AS kind,n.nspname AS object,p,has_schema_privilege($1,n.oid,p) AS allowed
        FROM pg_namespace n CROSS JOIN unnest(ARRAY['USAGE','CREATE']) p WHERE ${app}
        UNION ALL SELECT 'table',n.nspname||'.'||c.relname,p,has_table_privilege($1,c.oid,p)
        FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
        CROSS JOIN unnest(ARRAY['SELECT','INSERT','UPDATE','DELETE','TRUNCATE','REFERENCES','TRIGGER','MAINTAIN']) p
        WHERE c.relkind='r' AND ${app}
        UNION ALL SELECT 'column',n.nspname||'.'||c.relname||'.'||a.attname,p,has_column_privilege($1,c.oid,a.attnum,p)
        FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace JOIN pg_attribute a ON a.attrelid=c.oid
        CROSS JOIN unnest(ARRAY['SELECT','INSERT','UPDATE','REFERENCES']) p
        WHERE c.relkind='r' AND a.attnum>0 AND NOT a.attisdropped AND ${app}
        UNION ALL SELECT 'function',n.nspname||'.'||f.oid::regprocedure::text,'EXECUTE',has_function_privilege($1,f.oid,'EXECUTE')
        FROM pg_proc f JOIN pg_namespace n ON n.oid=f.pronamespace WHERE ${app} ORDER BY 1,2,3`;
    return (await db.query(sql, [role], { rowMode:'array' })).rows;
}

const parent = 'a'.repeat(32);
const lower = 'v02-stage:' + parent + ':0:author:';
const upper = lower.slice(0, -1) + ';';
const fallback = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb';
const job = i => '00000000-0000-4000-8000-' + String(i).padStart(12, '0');
const work = `INSERT INTO orchestration.scheduled_jobs(job_id,task_key,provider_id,work_reference,work_version,
    format_version,funding,resource_bounds,requested_eligible_at,priority,maximum_claims,enqueued_at,state,
    claims,version,terminal_confirmed,reason)
    SELECT ('00000000-0000-4000-8000-'||lpad(i::text,12,'0'))::uuid,
        'eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee','fixture',ref,'v1',1,4,'[]',now(),0,1,now(),6,0,1,false,0
    FROM (`;
const extract = plan => ({ type:plan['Node Type'], index:plan['Index Name'], condition:plan['Index Cond'],
    rows:plan['Actual Rows'], loops:plan['Actual Loops'], sharedHits:plan['Shared Hit Blocks'] });
async function exercise(portable) {
    const root = await mkdtemp(join(tmpdir(), 'orchestrix-index-'));
    const name = portable ? 'fixture_portable' : 'engineering_orchestrator_test';
    const owner = portable ? 'fixture_owner' : 'orchestrator_test_owner';
    const runtime = portable ? 'fixture_runtime' : 'orchestrator_test';
    let db;
    try {
        db = new PGlite(root);
        await db.exec(`CREATE ROLE ${owner}; CREATE ROLE ${runtime}`);
        await db.exec(`CREATE DATABASE ${name} OWNER ${owner}`);
        await db.close();
        db = new PGlite(root, { database:name });
        assert.equal((await db.query('SHOW server_version')).rows[0].server_version, '17.5');
        await db.exec(`REVOKE ALL ON SCHEMA public FROM PUBLIC; SET ROLE ${owner}; SET orchestrix.runtime_role='${runtime}'`);
        const files = (await readdir(directory)).filter(f => f.startsWith('portable.') === portable)
            .sort((a,b) => Number(a.match(/(\d+)__/)[1]) - Number(b.match(/(\d+)__/)[1]));
        assert.equal(files.length, 14);
        const migrate = async n => db.exec(await readFile(join(directory,files[n-1]),'utf8'));
        for (let i=1; i<=12; i++) await migrate(i);
        const originalGrants = await privileges(db, runtime);
        await migrate(13);
        assert.deepEqual(await privileges(db,runtime),originalGrants);
        const role = async r => db.exec('RESET ROLE; SET ROLE ' + r);
        await role(runtime);
        const currentUser = async () => (await db.query('SELECT current_user')).rows[0].current_user;
        assert.equal(await currentUser(), runtime);
        await db.exec("INSERT INTO orchestration.tasks(task_key,task_id,registered_at) VALUES('eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee','index-fixture',now())");
        await db.query(work + `SELECT i,CASE i WHEN 5000 THEN $1||'a' WHEN 4999 THEN $2||'0:outside'
            WHEN 5001 THEN $2||'A:outside' ELSE 'v02-stage:'||md5(i::text)||':0:author:other' END AS ref
            FROM generate_series(1,10000) i) seeded`, [lower,lower.slice(0,-1)]);
        await db.query(`INSERT INTO orchestration.clarification_events(event_id,job_id,job_version,event_kind,payload)
            SELECT job_id,job_id,1,5,CASE WHEN job_id=$1 THEN jsonb_build_object('Inputs',
                jsonb_build_object('FallbackFrom',$2::text)) ELSE '{"Inputs":{}}'::jsonb END FROM orchestration.scheduled_jobs`,
            [job(6000),fallback]);
        await role(owner);
        await db.exec('ANALYZE orchestration.scheduled_jobs; ANALYZE orchestration.clarification_events');
        await role(runtime);
        assert.equal(await currentUser(),runtime);
        const before = await explain(db,stage,[lower,upper]);
        assert(nodes(before).some(n => n['Node Type']==='Seq Scan' && n['Relation Name']==='scheduled_jobs'));
        const enqueueArgs = [[],false,0,lower,upper,null,null,fallback];
        const enqueueBefore = await explain(db,enqueue,enqueueArgs);
        console.log(JSON.stringify({lineage:portable?'portable':'legacy',phase:'prior-schema',stagePlan:before,enqueuePlan:enqueueBefore}));
        assert(nodes(enqueueBefore).some(n => n['Relation Name']==='clarification_events' && n['Rows Removed by Filter']>=9999));
        assert.deepEqual((await db.query(stage,[lower,upper])).rows.map(r=>r.job_id),[job(5000)]);
        assert.deepEqual((await db.query(enqueue,enqueueArgs)).rows.map(r=>r.job_id).sort(),[job(5000),job(6000)]);
        await role(owner);
        await migrate(14);
        await db.exec('ANALYZE orchestration.scheduled_jobs; ANALYZE orchestration.clarification_events');
        assert.deepEqual(await privileges(db,runtime),originalGrants);
        await role(runtime);
        assert.equal(await currentUser(),runtime);
        const after = await explain(db,stage,[lower,upper]);
        const access = nodes(after).find(n=>n['Index Name']==='scheduled_jobs_work_reference');
        assert(access && access['Index Cond'].includes('>=') && access['Index Cond'].includes('<') && access['Actual Rows']===1);
        const enqueueAfter = await explain(db,enqueue,enqueueArgs);
        const dependency = nodes(enqueueAfter).find(n=>n['Index Name']==='clarification_fallback_from');
        assert(dependency && dependency['Index Cond'].includes('FallbackFrom') && dependency['Actual Rows']===1);
        assert.deepEqual((await db.query(enqueue,enqueueArgs)).rows.map(r=>r.job_id).sort(),[job(5000),job(6000)]);
        await db.query(work+'SELECT 10001 AS i,$1::text AS ref) duplicate',[lower+'a']);
        assert.deepEqual((await db.query(stage,[lower,upper])).rows.map(r=>r.job_id).sort(),[job(5000),job(10001)]);
        assert.deepEqual((await db.query(stage,[upper+'unused:',upper+'unused;'])).rows,[]);
        await db.query(`INSERT INTO orchestration.clarification_events VALUES($1,$1,1,5,jsonb_build_object('Inputs',
            jsonb_build_object('FallbackFrom',$2::text)))`,[job(10001),fallback]);
        // Stage and fallback can both select the new job. UNION returns that identity just once.
        assert.deepEqual((await db.query(enqueue,enqueueArgs)).rows.map(r=>r.job_id).sort(),
            [job(5000),job(6000),job(10001)]);
        const sqlDigest = sql => createHash('sha256').update(sql).digest('hex');
        const summary = {stageSqlSha256:sqlDigest(stage),registrationSqlSha256:sqlDigest(enqueue),lineage:portable?'portable':'legacy',server:'17.5',runtime,seededJobs:10000,
            seededClarifications:10000,measuredWorkflows:0,privilegeDecisions:originalGrants.length,
            before:extract(nodes(before).find(n=>n['Relation Name']==='scheduled_jobs')),
            stage:extract(access),fallback:extract(dependency),duplicateRows:2,
            plans:{stageBefore:before,stageAfter:after,enqueueBefore,enqueueAfter}};
        console.log(JSON.stringify(summary));
    } finally { if(db) await db.close(); await rm(root,{recursive:true,force:true}); }
}
await exercise(false);
await exercise(true);
