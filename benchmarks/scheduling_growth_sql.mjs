// Supplemental in-process SQL experiment. Native driver, concurrency and IPC are separate gates.
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { createReadStream, mkdirSync, mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { createInterface } from 'node:readline';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

const [entry, seed] = process.argv.slice(2);
assert.ok(entry && seed, 'Pass the existing PGlite dist/index.js and validated domain seed file.');
const target = '71e97b02ba1bd6c5470b674cb9c210f5796d02e0';
const reference = 'c80903ea4e4c30c9cb37896f344d09450667bdac';
const { PGlite } = await import(pathToFileURL(resolve(entry)));
const pkg = JSON.parse(readFileSync(resolve(entry,'../../package.json')));
assert.equal(pkg.version,'0.3.14');
const adapter = 'src/Orchestrix.Persistence.PostgreSql/';
const source = (rev,name) => execFileSync('git',['show',rev+':'+adapter+name+'.cs'],{encoding:'utf8'});
const candidate = name => source(target,name);
const read = candidate('PostgreSqlSchedulingReads'), queue = candidate('PostgreSqlEligibleScheduling');
const auth = candidate('PostgreSqlDispatchAuthority'), storage = candidate('PostgreSqlSchedulingStorage');
const referenceSource = source(reference,'PostgreSqlSchedulingStorage').split('private static async Task<SchedulingSnapshot> LoadSchedulingAsync')[1]
    .split('private static async Task<bool> SaveSchedulingAsync')[0];
const raws = text => Array.from(text.matchAll(/"""\s*([\s\S]*?)\s*"""/g),m=>m[1].trim());
const literal = (text,prefix) => {
    const matches=raws(text).filter(q=>q.startsWith(prefix)); assert.equal(matches.length,1,prefix); return matches[0];
};
const match = (text,pattern) => {const m=text.match(pattern);assert.ok(m,pattern.toString());return m[1];};
const jobs = literal(storage,'SELECT j.job_id');
const format = match(storage,/"(SELECT format_version FROM orchestration.scheduler_state WHERE singleton)"/);
const byJob = jobs + match(read,/JobSelect \+ "([^"]+)"/);
const byAuthorityJob = jobs + match(auth,/JobSelect \+ "([^"]+)"/);
const checkpoint = literal(read,'SELECT event_id, job_version');
const [,first,last] = read.match(/predicate = registered \? "([^"]+)" : "([^"]+)"/);
const holds = literal(read,'SELECT a.scope');
const probe = literal(read,'SELECT EXISTS (SELECT FROM orchestration.scheduled_jobs j WHERE {predicate})');
const engineering = probe.replace('{predicate}',literal(read,'state IN (0, 1) AND governed'));
const expired = probe.replace('{predicate}',match(read,/SchedulingProbe.Expired => "([^"]+)"/));
const candidates = [jobs,literal(queue,'WHERE j.state'),literal(queue,'AND j.governed'),
    match(queue,/const string QueueOrder = "([^"]+)"/)].join(' ');
const ref = Array.from(referenceSource.matchAll(/db\.Command\(\s*(?:"""([\s\S]*?)"""|"([^"]+)")\s*\)/g),
    m=>(m[1]||m[2]).trim());
assert.equal(ref.length,10,'reference snapshot payload selections');
const key = (family,number) => (number>>>0).toString(16).padStart(8,'0')+'-'+family.toString(16).padStart(4,'0')+'-0001-0000-000000000000';
const id=key(1,-2), task=key(9,-2), workspace=key(5,0), principal=key(6,0);
const fields = (sql,args=[],check=()=>{})=>({sql,args,check});
const counts = n => rows => assert.equal(rows.length,n);
const selected = job => rows => {counts(1)(rows); assert.equal(rows[0][0],job);};
const boolean = expected => rows=>assert.deepEqual(rows,[[expected]]);
const queries = {
    reference: ref.map(q=>fields(q)),
    discovery: [fields(engineering,[],boolean(true)),fields(expired,[],boolean(false))],
    empty: [fields(engineering,[],boolean(false)),fields(expired,[],boolean(false))],
    candidatePage: [fields(candidates,[new Date().toISOString(),null,null,null,32],selected(key(1,-3)))],
    checkpoint: [fields(format,[],counts(1)),fields(byJob,[id],selected(id)),fields(checkpoint+last,[id],counts(1)),
        fields(checkpoint+first,[id],counts(1)),fields(holds,[id,1],counts(3))],
    authority: [fields(format,[],counts(1)),fields(byAuthorityJob,[id],selected(id)),fields(checkpoint+first,[id],counts(1)),
        fields(checkpoint+last,[id],counts(1)),fields(literal(auth,'SELECT s.workspace_id'),[task],counts(0)),
        fields(literal(auth,'SELECT p.principal_id'),[workspace,[principal]],rows=>assert.deepEqual(rows,[[principal,1,1,1]])),
        fields(match(auth,/"(SELECT to_regclass\('accounting.member_credit_events'\) IS NOT NULL)"/),[],boolean(true)),
        fields(literal(auth,'SELECT EXISTS(SELECT FROM accounting.member_credit_events'),[workspace,principal,'0'],rows=>assert.deepEqual(rows,[[false,null]]))]
};

const base='diagnostics/v041-sql';mkdirSync(base,{recursive:true});
const receipt=mkdtempSync(base+'/measurement-');
const report={reference,target,harness:execFileSync('git',['rev-parse','HEAD'],{encoding:'utf8'}).trim(),node:process.version,
    seedSha256:createHash('sha256').update(readFileSync(seed)).digest('hex'),pglite:pkg.version,passed:false,arms:[]};
const save=()=>writeFileSync(join(receipt,'summary.json'),JSON.stringify(report,null,2)+'\n');
const db=new PGlite();
console.log(receipt);
save();

async function insert(tx,table,columns,types,rows,suffix='') {
    if (!rows.length) return;
    const expression=types.split(' ').map((type,i)=>type==='jsonb'?'r->'+i:'(r->>'+i+')::'+type);
    await tx.query('INSERT INTO '+table+' ('+columns+') SELECT '+expression.join(',')+' FROM jsonb_array_elements($1::jsonb) AS r '+suffix,[JSON.stringify(rows)]);
}
async function load(tx,d) {
    await insert(tx,'orchestration.workspace_membership_events','workspace_id,principal_id,revision,member_role,member_status,actor_id,recorded_at',
        'uuid uuid bigint smallint smallint uuid timestamptz',d.MembershipEvents.map(e=>[e.Membership.Workspace,e.Membership.Principal,e.Membership.Revision,e.Membership.Role,e.Membership.Status,e.Actor,e.RecordedAt]));
    await insert(tx,'accounting.capacity_accounts','account_id,scope,scope_id,resource_kind,capacity,initial_consumed,consumed,reserved',
        'uuid smallint text smallint numeric numeric numeric numeric',d.Accounts.map(a=>[a.Definition.Id,a.Definition.Scope,a.Definition.ScopeId,a.Definition.Resource.Kind,a.Definition.Limit,a.Definition.InitialConsumed,a.Consumed,a.Reserved]),
        'ON CONFLICT (account_id) DO UPDATE SET consumed=EXCLUDED.consumed,reserved=EXCLUDED.reserved');
    await insert(tx,'orchestration.tasks','task_key,task_id,registered_at','uuid text timestamptz',d.Jobs.map(j=>[j.Work.TaskId,j.Work.TaskId,j.EnqueuedAt]));
    await insert(tx,'orchestration.scheduled_jobs','job_id,task_key,provider_id,work_reference,work_version,format_version,funding,resource_bounds,requested_eligible_at,priority,maximum_claims,enqueued_at,eligible_at,state,claims,version,lease_owner,lease_token,lease_epoch,lease_expires_at,dispatch_id,terminal_confirmed,reason,governed',
        'uuid uuid text text text smallint smallint jsonb timestamptz integer integer timestamptz timestamptz smallint integer bigint text uuid bigint timestamptz uuid boolean smallint boolean',
        d.Jobs.map(j=>[j.Work.Id,j.Work.TaskId,j.Work.ProviderId,j.Work.WorkReference,j.Work.WorkVersion,1,j.Work.Funding,j.Work.Resources,j.Work.EligibleAt,j.Work.Priority,j.Work.MaximumClaims,j.EnqueuedAt,j.EligibleAt,j.State,j.Claims,j.Version,j.Lease?.WorkerId,j.Lease?.Token,j.Lease?.Epoch,j.LeaseExpiresAt,j.DispatchId,j.TerminalConfirmed,j.Reason,j.Governed]));
    await insert(tx,'accounting.resource_reservations','job_id,lease_epoch,account_id,reserved_amount,held_amount,actual_amount',
        'uuid bigint uuid numeric numeric numeric',d.Reservations.map(r=>[r.JobId,r.Epoch,r.AccountId,r.Reserved,r.Held,r.Actual]));
    await insert(tx,'accounting.settlement_events','event_id,job_id,format_version,terminal_confirmed,observations,evidence_reference,recorded_at',
        'uuid uuid smallint boolean jsonb text timestamptz',d.Settlements.map(s=>[s.Evidence.Id,s.Evidence.JobId,s.Evidence.FormatVersion,s.Evidence.TerminalConfirmed,s.Evidence.Observations,s.Evidence.EvidenceReference,s.RecordedAt]));
    await insert(tx,'orchestration.clarification_events','event_id,job_id,job_version,event_kind,payload',
        'uuid uuid bigint smallint jsonb',d.Clarifications.map(c=>[c.Id,c.JobId,c.Version,c.Kind,c]));
}

function traceNodes(plan,out) {
    if (plan['Relation Name']) {
        const loops=plan['Actual Loops'];
        out.push({relation:plan['Relation Name'],type:plan['Node Type'],index:plan['Index Name']||null,loops,
            examined:loops*(plan['Actual Rows']+(plan['Rows Removed by Filter']||0)+(plan['Rows Removed by Index Recheck']||0))});
    } else if (plan['Index Name']) out.push({index:plan['Index Name'],type:plan['Node Type'],examined:0});
    for (const child of plan.Plans||[]) traceNodes(child,out);
}
async function measure(arm,name,round) {
    await db.exec('BEGIN; SET LOCAL ROLE fixture_runtime;');
    try {
        if(name==='empty') await db.query("UPDATE orchestration.scheduled_jobs SET eligible_at='2099-01-01' WHERE job_id=$1",[key(1,-3)]);
        const steps=queries[name], values=[];
        let rowsPerStatement, planDetails;
        for (let iter=0;iter<=5;iter++) {
            const rows=[];
            const start=performance.now();
            for (const step of steps) {
                const data=(await db.query(step.sql,step.args,{rowMode:'array'})).rows;
                rows.push(data.length);step.check(data);
            }
            const elapsed=performance.now()-start;
            if(iter) values.push(elapsed);
            if(rowsPerStatement) assert.deepEqual(rows,rowsPerStatement); else rowsPerStatement=rows;
        }
        if(name==='reference') assert.equal(rowsPerStatement.reduce((s,v)=>s+v,0),7*arm.terminal+19);
        if(round===1) {
            planDetails=[];
            for (const [i,step] of steps.entries()) {
                const {rows}=await db.query('EXPLAIN (ANALYZE,BUFFERS,FORMAT JSON,TIMING OFF) '+step.sql,step.args);
                const raw=rows[0]['QUERY PLAN'][0], scans=[];
                traceNodes(raw.Plan,scans);
                assert.equal(raw.Plan['Actual Rows'],rowsPerStatement[i]);
                planDetails.push({sqlDigest:createHash('sha256').update(step.sql).digest('hex'),scans,raw});
            }
        }
        const ranked=values.toSorted((a,b)=>a-b);
        arm.measurements.push({name,round,statements:steps.length,rowsPerStatement,latencyMs:values,p50Ms:ranked[2],p95Ms:ranked[4],maxMs:ranked[4],planDetails});
        save();
    } finally {await db.exec('ROLLBACK');}
}

try {
    report.postgres=(await db.query('SHOW server_version')).rows[0].server_version;
    assert.match(report.postgres,/^17\.5/);
    const sql=adapter+'Migrations/Sql';
    await db.exec("CREATE ROLE fixture_runtime; SET orchestrix.runtime_role='fixture_runtime'; REVOKE ALL ON SCHEMA public FROM PUBLIC;");
    const migrations=execFileSync('git',['ls-tree','-r','--name-only',target,'--',sql],{encoding:'utf8'})
        .split('\n').filter(f=>f.includes('/portable.')).sort();
    assert.equal(migrations.length,12);
    for(const f of migrations) await db.exec(execFileSync('git',['show',target+':'+f],{encoding:'utf8'}));
    let batches=0,terminal=0;
    for await(const line of createInterface({input:createReadStream(seed),crlfDelay:Infinity})) {
        const delta=JSON.parse(line);await db.transaction(tx=>load(tx,delta));
        if (batches===0) report.seedClockAnchor = delta.Jobs.find(j=>j.State===3).EnqueuedAt;
        terminal+=delta.Settlements.length;
        if([0,100,1000,10000].includes(terminal)) {
            const arm={terminal,measurements:[]};report.arms.push(arm);save();
            await db.exec('ANALYZE');
            assert.deepEqual((await db.query('SELECT consumed,reserved FROM accounting.capacity_accounts WHERE resource_kind=8')).rows.map(a=>[Number(a.consumed),Number(a.reserved)]),[[terminal,2]]);
            const order=Object.keys(queries);
            for (const round of [1,2]) for (const name of round===1?order:order.toReversed()) await measure(arm,name,round);
            const live = (await db.query(`SELECT count(*) AS n FROM orchestration.scheduled_jobs WHERE state=3 AND
                enqueued_at <= statement_timestamp() AND lease_expires_at > statement_timestamp()`)).rows[0].n;
            assert.equal(live,2,'Both dispatched comparison jobs must be current throughout measurement');
            console.log('completed SQL growth size',terminal);
        }
        batches++;
    }
    assert.equal(batches,101);assert.equal(report.arms.length,4);
    report.passed=true;
} catch(error) {
    report.failure=String(error.message).slice(0,500);process.exitCode=1;console.error(report.failure);
} finally {save();await db.close();}
