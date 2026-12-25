import { bindSchemaConstants } from './migration-inventory.mjs';
// Optional SQL-only check on a disposable in-memory WebAssembly PostgreSQL 17 engine.
// Invoke from the repository root. The native, multi-process Npgsql suites are separate gates.
import assert from 'node:assert/strict';
import {execFileSync} from 'node:child_process';
import { checkOperationalQuerySql } from './v04-query-sql.mjs';
import { checkDispatchAuthoritySql } from './v04-1-authority-sql.mjs';
import { checkIncidentSql } from './v04-incident-sql.mjs';
import { checkBuildLifecycleSchema } from './build-lifecycle-schema.mjs';
import { readFileSync, readdirSync } from 'node:fs';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

if (process.argv.length < 3 || process.argv.length > 4) throw new Error('Provide the local PGlite ESM entry path and optional built persistence test DLL');
const { PGlite } = await import(pathToFileURL(resolve(process.argv[2])));
const sqlDirectory = 'src/Orchestrix.Persistence.PostgreSql/Migrations/Sql';
const directory = 'src/Confluxor.Persistence.PostgreSql/Migrations';
const history = readFileSync(directory + '/MigrationHistorySql.cs', 'utf8');
const boundary = readFileSync(directory + '/PortableBoundarySql.cs', 'utf8');

function rawLiteral(source, declaration) {
    const start = source.indexOf(declaration);
    assert(start >= 0, 'Missing SQL declaration');
    const literal = source.slice(start).match(/""".*?\n([\s\S]*?)\n\s*""";/);
    assert(literal, 'Missing SQL literal');
    return literal[1].trim();
}

const schemaMarker = 'orchestrix:portable-v1:migration-metadata';
const tableMarker = 'orchestrix:portable-v1:schema-migrations';
const bootstrap = rawLiteral(history, 'string BootstrapSchema =') + schemaMarker +
    rawLiteral(history, 'string BootstrapTable =') + tableMarker + "';";
const inspect = bindSchemaConstants(rawLiteral(boundary, 'internal static string Schema')
    .replaceAll('{{MigrationHistorySql.PortableMarker}}', schemaMarker)
    .replaceAll('{{MigrationHistorySql.PortableTableMarker}}', tableMarker),
    readFileSync("src/Confluxor.Persistence.PostgreSql/Migrations/PortableBoundarySql.cs", "utf8"),
    readFileSync("src/Confluxor.Core/PersonalBuildLimits.cs", "utf8"));
// Prepare the SQL exercised by the production adapter, including its positional parameter types.
const adapter = readFileSync('src/Confluxor.Persistence.PostgreSql/PostgreSqlOperationalEvents.cs', 'utf8');
const statements = [...adapter.matchAll(/"""\s*([\s\S]*?)\s*"""/g)].map(m => m[1].trim());
function statement(prefix, parameterCount) {
    const matches = statements.filter(sql => sql.startsWith(prefix) && (parameterCount === undefined ||
        Math.max(...[...sql.matchAll(/\$(\d+)\b/g)].map(match => Number(match[1]))) === parameterCount));
    assert.equal(matches.length, 1, 'Ambiguous or missing adapter statement ' + prefix);
    return matches[0];
}

async function deliverySql(db) {
    const workspace = 'db418f84-5459-4fd3-b4d0-e0d2886fa371';
    const destination = 'df4400cf-01dd-42b4-9e49-5d6ef9d8b588';
    const cases = [
        ['allocate', 'uuid,bigint', 'INSERT INTO observability.operational_streams'],
        ['append', 'uuid,bigint,text,uuid,uuid,uuid,bigint,uuid,uuid,bigint,int,int,timestamptz,text,text,numeric,numeric,numeric',
            'INSERT INTO observability.operational_events', 18],
        ['caught_up', 'uuid,uuid', 'SELECT c.cursor_value, c.expired'],
        ['register_consumer', 'uuid,uuid', 'INSERT INTO observability.operational_consumers'],
        ['lock_consumer', 'uuid,uuid', 'SELECT cursor_value, expired'],
        ['page', 'uuid,bigint,uuid,uuid,timestamptz,int', 'SELECT sequence,schema_version'],
        ['offer', 'uuid,uuid,bigint', 'UPDATE observability.operational_consumers SET offered_through='],
        ['acknowledge', 'uuid,uuid,bigint,bigint', 'UPDATE observability.operational_consumers SET cursor_value='],
        ['prune', 'timestamptz,int', 'WITH candidate AS']
    ];
    for (const [name, types, prefix, parameterCount] of cases)
        await db.exec('PREPARE ' + name + '(' + types + ') AS ' + statement(prefix, parameterCount));
    const scope = "'" + workspace + "'";
    const key = scope + ",'" + destination + "'";
    const exec = async (name, values) => (await db.exec('EXECUTE ' + name + '(' + values + ')'))[0];
    assert.equal((await exec('allocate', scope + ',2')).rows[0].last_sequence, 2);
    for (const id of [1,2]) {
        await exec('append', scope + ',' + id + ",'job',NULL,NULL,NULL,NULL,NULL,NULL,NULL,0,NULL,now(),NULL,NULL,NULL,NULL,NULL");
    }
    // A missing consumer requires registration even if it has no events. A consumer with
    // unacknowledged rows must still use the transactional offer and acknowledgement path.
    assert.deepEqual((await exec('caught_up', key)).rows, []);
    await exec('register_consumer', key);
    assert.deepEqual((await exec('caught_up', key)).rows, []);
    assert.equal((await exec('lock_consumer', key)).rows[0].cursor_value, 0);
    assert.deepEqual((await exec('page',scope + ',0,NULL,NULL,NULL,1')).rows.map(r => r.sequence), [1]);
    await exec('offer', key + ',1');
    assert.equal((await exec('acknowledge', key + ',0,2')).affectedRows, 0);
    assert.equal((await exec('acknowledge', key + ',0,1')).affectedRows, 1);
    assert.equal((await exec('acknowledge', key + ',0,1')).affectedRows, 0);
    assert.deepEqual((await exec('page',scope + ',1,NULL,NULL,NULL,1')).rows.map(r => r.sequence), [2]);
    // Artificially age only this fixture's projection as the fixture owner.
    await db.exec('RESET ROLE; UPDATE observability.operational_events SET persisted_at=now()-interval \'3 days\'; SET ROLE fixture_runtime');
    assert.equal((await exec('prune', "now()-interval '1 day',1")).rows[0].count, 1);
    assert.equal((await exec('prune', "now()-interval '1 day',1")).rows[0].count, 1);
    const progress = (await exec('lock_consumer', key)).rows[0];
    assert.deepEqual(progress, {cursor_value: 1, expired: 1});
    assert.deepEqual((await exec('caught_up', key)).rows, [progress]);
    // Compare only the SQL for a registered, caught-up consumer. PGlite runs in-process.
    const lockedPoll = async () => db.transaction(async tx => {
        await tx.exec('EXECUTE register_consumer(' + key + ')');
        const current = (await tx.exec('EXECUTE lock_consumer(' + key + ')'))[0].rows[0];
        const page = await tx.exec('EXECUTE page(' + scope + ',' + current.cursor_value + ',NULL,NULL,NULL,64)');
        assert.equal(page[0].rows.length, 0);
        return current;
    });
    const readOnlyPoll = async () => (await exec('caught_up', key)).rows[0];
    for (const [name, poll] of [['locked', lockedPoll], ['readOnly', readOnlyPoll],
                                ['readOnly', readOnlyPoll], ['locked', lockedPoll]]) {
        for (let i = 0; i < 8; i++) assert.deepEqual(await poll(), progress);
        const start = performance.now();
        const cpu = process.cpuUsage();
        for (let i = 0; i < 128; i++) assert.deepEqual(await poll(), progress);
        const used = process.cpuUsage(cpu);
        console.log('SQL-only empty consumer poll', JSON.stringify({name, polls:128,
            cpuMsPerPoll:(used.user + used.system)/128000, wallMsPerPoll:(performance.now() - start)/128}));
    }
    const foreign = scope + ",'1cb1a901-e48c-4cd6-9ffa-e4d25d555f32'";
    assert.deepEqual((await exec('caught_up', foreign)).rows, []);
    assert.equal((await exec('allocate',scope + ',1')).rows[0].last_sequence, 3);
    await exec('append', scope + ",3,'job',NULL,NULL,NULL,NULL,NULL,NULL,NULL,0,NULL,now(),NULL,NULL,NULL,NULL,NULL");
    assert.deepEqual((await exec('caught_up', key)).rows, []);
}
// Supplemental database-only measurement. No HTTP listener, product worker, synthetic inference or exporter.
async function measureOutboxSql(db) {
    const warmup = 8;
    const measured = 64;
    const workspace = 'd8517a20-c44e-4ffe-9606-455001195b5d';
    const admin = '7390b84f-0831-4bc5-b714-cbdc56b4fc72';
    const source = readFileSync('src/Confluxor.Persistence.PostgreSql/PostgreSqlSchedulingStorage.cs','utf8');
    const membershipSql = [...source.matchAll(/"""\s*([\s\S]*?)\s*"""/g)].map(m => m[1].trim())
        .find(sql => sql.startsWith('INSERT INTO orchestration.workspace_membership_events'));
    assert(membershipSql, 'Missing scheduling membership producer SQL');
    await db.exec('PREPARE membership(uuid,uuid,bigint,smallint,smallint,uuid,timestamptz) AS ' + membershipSql);
    const allocationBytes = async () => Number((await db.query(`
        SELECT pg_total_relation_size('observability.operational_events'::regclass) +
               pg_total_relation_size('observability.operational_streams'::regclass) AS bytes`)).rows[0].bytes);
    const metrics = {transactionMs: [], outboxSqlMs: [], postCommitReadMs: [], beginToVisibleMs: []};
    const readEffects = new Set();
    let startBytes;
    // Index 0 is the workspace bootstrap. Every subsequent revision-1 event is a distinct invitation.
    for (let index = 0; index <= warmup + measured; index++) {
        const principal = index === 0 ? admin : '0b7b5691-ed01-431d-aed0-' + index.toString(16).padStart(12,'0');
        const sequence = index + 1;
        const actor = index === 0 ? 'NULL' : "'" + admin + "'";
        const status = index === 0 ? 1 : 0;
        const role = index === 0 ? 1 : 0;
        const observation = "clock_timestamp()";
        const member = `EXECUTE membership('${workspace}','${principal}',1,${role},${status},${actor},${observation})`;
        const allocate = `EXECUTE allocate('${workspace}',1)`;
        const append = `EXECUTE append('${workspace}',${sequence},'membership',NULL,NULL,NULL,NULL,NULL,'${principal}',1,
            ${status},${role},${observation},NULL,NULL,NULL,NULL,NULL)`;
        const read = `EXECUTE page('${workspace}',${index},NULL,NULL,NULL,1)`;
        if (index === warmup + 1) startBytes = await allocationBytes();
        const started = performance.now();
        let insertElapsed;
        await db.transaction(async tx => {
            await tx.exec(member);
            const insertStart = performance.now();
            const allocation = await tx.exec(allocate);
            assert.equal(allocation[0].rows[0].last_sequence, sequence);
            await tx.exec(append);
            insertElapsed = performance.now() - insertStart;
        });
        const committed = performance.now();
        // Independent command after the transaction callback and COMMIT acknowledgement have both returned.
        const page = (await db.exec(read))[0].rows;
        const visible = performance.now();
        assert.equal(page.length,1);
        assert.equal(page[0].workspace_id,workspace);
        assert.equal(page[0].source_id,principal);
        assert.equal(page[0].sequence,sequence);
        if (index > warmup) {
            readEffects.add(page[0].source_id);
            metrics.transactionMs.push(committed - started);
            metrics.outboxSqlMs.push(insertElapsed);
            metrics.postCommitReadMs.push(visible - committed);
            metrics.beginToVisibleMs.push(visible - started);
        }
    }
    assert.equal(readEffects.size,measured);
    const durable = (await db.query(`SELECT count(*) AS matched
        FROM observability.operational_events e
        JOIN orchestration.workspace_membership_events m ON m.workspace_id=e.workspace_id AND m.principal_id=e.source_id
            AND m.revision=e.source_version AND m.member_role=e.reason AND m.member_status=e.state
        WHERE e.workspace_id=$1 AND e.sequence>$2 AND e.kind='membership'`, [workspace,warmup+1])).rows[0].matched;
    assert.equal(durable, measured);
    const summary = {};
    for (const [name,values] of Object.entries(metrics)) {
        values.sort((a,b) => a-b);
        const rank = fraction => Number(values[Math.ceil(fraction*values.length)-1].toFixed(3));
        summary[name] = {p50: rank(.5), p95: rank(.95), n: values.length};
    }
    const endBytes = await allocationBytes();
    console.log('SQL-only outbox measurement', JSON.stringify({warmupInvitations: warmup, measuredInvitations: measured,
        uniqueCommittedAndVisible: durable, lost: measured - durable, combinedRelationBytesBefore: startBytes,
        combinedRelationBytesAfter: endBytes, combinedRelationGrowth: endBytes-startBytes, ...summary}));
}

async function healthAndReviewSql(db) {
    const health = rawLiteral(readFileSync('src/Confluxor.Persistence.PostgreSql/RuntimeHealthReader.cs','utf8'),
        'const string query');
    const snapshot = async () => (await db.query(health,[],{rowMode:'array'})).rows[0];
    const empty = await snapshot();
    assert.deepEqual(empty.slice(0,9), [0,0,0,0,0,0,0,null,0]);
    assert(empty[9] > 0 && Number.isInteger(empty[10]) && empty[10] >= 0);
    const scope = '5bd0efcb-bad7-4102-8cec-e62136773b41';
    const task = '68868107-4819-4613-93c7-e33ccbf1a17a';
    const run = '4375463b-6e53-4ae0-a74c-e7002bbc19e0';
    const job = '91ffe18b-2a45-4b07-bc62-93c611b9de89';
    const dispatch = '3a812920-51e8-4d25-b8f8-1e91cb99319c';
    const q = v => "'" + v + "'"; // Only constants defined by this fixture.
    await db.query("INSERT INTO orchestration.tasks(task_key,task_id,registered_at) VALUES($1,$2,now())",[task,task]);
    await db.query(`INSERT INTO orchestration.scheduled_jobs(job_id,task_key,provider_id,work_reference,work_version,
        format_version,funding,resource_bounds,requested_eligible_at,priority,maximum_claims,enqueued_at,eligible_at,state,
        claims,version,terminal_confirmed,reason) VALUES($1,$2,'fixture','fixture','v1',1,4,'[]',
        now()-interval '2 minutes',0,3,now()-interval '2 minutes',now()-interval '1 minute',0,0,1,false,0)`,[run,task]);
    const queued = await snapshot();
    assert.equal(queued[0], 1);
    assert(queued[7] >= 59 && queued[7] < 65);
    const reference = 'v02-stage:' + run.replaceAll('-','') + ':' + job.replaceAll('-','') + ':review:' + 'b'.repeat(64);
    await db.query(`INSERT INTO orchestration.scheduled_jobs(job_id,task_key,provider_id,work_reference,work_version,
        format_version,funding,resource_bounds,requested_eligible_at,priority,maximum_claims,enqueued_at,
        state,claims,version,lease_owner,lease_token,lease_epoch,lease_expires_at,dispatch_id,terminal_confirmed,reason)
        VALUES($1,$2,'fixture',$3,'v1',1,4,'[]',now(),0,3,now(),5,2,5,'fixture',$1,2,now()-interval '5 seconds',$4,true,0)`,
        [job,task,reference,dispatch]);
    assert.equal((await snapshot())[6], 1);
    const checkpoint = {Inputs:{Authority:{Scope:{Workspace:scope, Task:task}}}};
    await db.query('INSERT INTO orchestration.clarification_events VALUES($1,$2,3,7,$3::jsonb)',
        [dispatch,job,JSON.stringify(checkpoint)]);
    const file = readFileSync('src/Confluxor.Persistence.PostgreSql/PostgreSqlOperationalReviewStore.cs','utf8');
    const expressions = [...file.matchAll(/"""\s*([\s\S]*?)\s*"""/g)].map(m=>m[1].trim());
    const signatures = ['uuid,uuid,uuid,uuid', 'uuid,uuid,uuid,uuid,text,text,smallint,smallint,smallint',
        'uuid,uuid,uuid,uuid,text,text,smallint,smallint,smallint', 'uuid,uuid[]'];
    assert.equal(expressions.length, signatures.length);
    for (const [i,expression] of expressions.entries())
        await db.exec('PREPARE review' + i + '(' + signatures[i] + ') AS ' + expression);
    const runQuery = async (index, values) => (await db.exec('EXECUTE review' + index + '(' + values + ')'))[0];
    const binding = [dispatch,run,scope,task].map(q).join(',');
    const firstValue = result => Object.values(result.rows[0])[0];
    assert.equal(firstValue(await runQuery(0,binding)), false);
    await db.query(`INSERT INTO accounting.settlement_events VALUES($1,$2,1,true,'[]',$3,now())`,
        [run,job,'execution:'+dispatch.replaceAll('-','')]);
    assert.equal(firstValue(await runQuery(0,binding)), true);
    assert.equal(firstValue(await runQuery(0,[dispatch,run,job,task].map(q).join(','))), false);
    const outcome = [scope,task,run,dispatch,'a'.repeat(64),'revise'].map(q).join(',') + ',0,1,0';
    assert.equal((await runQuery(1,outcome)).affectedRows, 1);
    assert.equal((await runQuery(1,outcome)).affectedRows, 0);
    assert.equal(firstValue(await runQuery(2,outcome)), true);
    assert.equal(firstValue(await runQuery(2,outcome.replace("'revise'", "'reject'"))), false);
    assert.equal((await runQuery(3, q(scope) + ',ARRAY[' + q(run) + ']::uuid[]')).rows[0].warnings, 1);
    assert.equal((await runQuery(3, q(job) + ',ARRAY[' + q(run) + ']::uuid[]')).rows.length, 0);
}

const stages = readdirSync(sqlDirectory).filter(f => f.startsWith('portable.')).sort();
assert.equal(stages.length, 61);
assert.deepEqual(stages.slice(-26), ['portable.1036__project_execution.sql', 'portable.1037__project_profiles.sql', 'portable.1038__engineering_run_intents.sql', 'portable.1039__engineering_source_baselines.sql', 'portable.1040__remote_build_verification.sql', 'portable.1041__subscription_input_limits.sql', 'portable.1042__subscription_sender_authority.sql', 'portable.1043__subscription_sender_engineering_scope.sql', 'portable.1044__subscription_sender_checkpoint_scalars.sql', 'portable.1045__metered_sender_authority.sql', 'portable.1046__subscription_sender_author_recovery.sql', 'portable.1047__subscription_sender_recovery_continuity.sql', 'portable.1048__subscription_sender_execution_budget.sql', 'portable.1049__stored_subscription_input_limits.sql', 'portable.1050__subscription_sender_checkpoint_flag.sql', 'portable.1051__engineering_task_execution.sql', 'portable.1052__build_execution_lifecycle.sql', 'portable.1053__typed_subscription_sender_authority.sql', 'portable.1054__legacy_build_author_adoption.sql', 'portable.1055__admitted_review_renewal.sql', 'portable.1056__sender_authority_refusal_reasons.sql', 'portable.1057__sender_execution_window_bound.sql', 'portable.1058__build_input_limit_reason.sql', 'portable.1059__build_revision_rounds.sql', 'portable.1060__build_verification_failures.sql', 'portable.1061__build_candidate_checks.sql']);
const historicalStages = stages.filter(file => file < "portable.1039__");
await checkBuildLifecycleSchema(PGlite, stages, file => readFileSync(`${sqlDirectory}/${file}`, 'utf8'),
    rawLiteral(boundary, 'internal const string BuildLifecycleStage'));
const db = new PGlite();
try {
    const version = (await db.query('SHOW server_version')).rows[0].server_version;
    assert.match(version, /^17\./);
    await db.exec("CREATE ROLE fixture_runtime; SET orchestrix.runtime_role='fixture_runtime'; REVOKE ALL ON SCHEMA public FROM PUBLIC;");
    await db.exec(bootstrap);
    async function inspectStage(migrations) {
        const parameters = ['postgres','fixture_runtime',true,...stages.slice(0,19).map((_, index) => index < migrations)];
        const stageObjects = await db.query(`SELECT (to_regclass('orchestration.personal_workspace') IS NOT NULL) = $1
               AND (to_regclass('orchestration.membership_directory_by_principal') IS NOT NULL) = $2
               AND (to_regclass('orchestration.installation_stop_policy') IS NOT NULL) = $3
               AND (to_regclass('orchestration.bootstrap_owner_fence') IS NOT NULL) = $4
               AND (to_regclass('orchestration.engineering_generation') IS NOT NULL) = $5
               AND (to_regclass('accounting.global_funding_ceilings') IS NOT NULL) = $6
               AND (to_regclass('accounting.funding_wake_progress') IS NOT NULL) = $7
               AND (to_regclass('orchestration.workspace_name_events') IS NOT NULL) = $8
               AND (to_regclass('orchestration.workspace_provider_policy_events') IS NOT NULL) = $9
               AND (to_regclass('orchestration.team_workspace_creation') IS NOT NULL) = $10
               AND (to_regclass('orchestration.workspace_provider_read_delegations') IS NOT NULL) = $11
               AND (to_regclass('orchestration.telemetry_profiles') IS NOT NULL) = $12
               AND (to_regclass('orchestration.workspace_routing_policy_limits') IS NOT NULL) = $13
               AND (to_regclass('orchestration.workspace_governance_delegations') IS NOT NULL) = $13`, [migrations >= 20, migrations >= 21, migrations >= 22, migrations >= 23, migrations >= 24, migrations >= 25, migrations >= 26, migrations >= 27, migrations >= 29, migrations >= 30, migrations >= 31, migrations >= 32, migrations >= 33]);
        const personalIndexes = await db.query(`SELECT (to_regclass('observability.personal_governance_actor_seek') IS NOT NULL)=$1
               AND (to_regclass('observability.personal_governance_request_head') IS NOT NULL)=$1`, [migrations >= 28]);
        const allocationStage = await db.query(`SELECT (to_regclass('accounting.funding_allocation_events') IS NOT NULL) = $1
               AND (to_regclass('accounting.funding_allocation_positions') IS NOT NULL) = $1`, [migrations >= 34]);
        const securityStage = await db.query(`SELECT (SELECT count(*) FROM pg_constraint c
                WHERE c.conrelid IN (to_regclass('observability.operational_events'), to_regclass('observability.governance_archive'))
                  AND c.conname='operational_security_decision' AND c.contype='c' AND c.convalidated
                  AND pg_get_constraintdef(c.oid,true)='CHECK (kind <> ''security-decision''::text OR state IS NOT NULL AND (state = ANY (ARRAY[1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13])) AND source_id IS NULL AND source_version IS NULL AND (reason IS NULL OR reason >= 0 AND reason <= ' || CASE WHEN $2 THEN '17' ELSE '16' END || '))') = CASE WHEN $1 THEN 2 ELSE 0 END`, [migrations >= 35, migrations >= 52]);
        return Object.values(stageObjects.rows[0])[0] === true && Object.values(personalIndexes.rows[0])[0] === true && Object.values(allocationStage.rows[0])[0] === true && Object.values(securityStage.rows[0])[0] === true &&
            Object.values((await db.query(inspect, parameters)).rows[0])[0];
    }
    const securityStream = 'ee000000-0000-4000-a000-000000000013';
    const securityRow = `INSERT INTO observability.operational_events
        (workspace_id,sequence,schema_version,kind,state,source_id,observed_at)
        VALUES($1,$2,1,'security-decision',$3,$4,now())`;
    const historicalAccount = 'fefaffd2-e55d-4bc5-916e-f272aa1dccdb';
    for (let i = 0; i <= historicalStages.length; i++) {
        if (i > 0) await db.exec(readFileSync(sqlDirectory + '/' + historicalStages[i - 1], 'utf8'));
        assert.equal(await inspectStage(i), true, 'Portable boundary rejected stage ' + i);
        if (i === 19 || i === 34) {
            // Retain the V05 rejection and verify it still holds immediately before 1035.
            await db.exec('BEGIN; SET LOCAL ROLE fixture_runtime;');
            try {
                await db.query('INSERT INTO observability.operational_streams VALUES($1,2)', [securityStream]);
                await db.query(securityRow,[securityStream,1,7,null]);
                for (const [kind,source] of [[0,null],[13,null],[7,securityStream],[null,null]]) {
                    await db.exec('SAVEPOINT rejected_security_row');
                    await assert.rejects(db.query(securityRow,[securityStream,2,kind,source]), e => e.code === '23514');
                    await db.exec('ROLLBACK TO SAVEPOINT rejected_security_row; RELEASE SAVEPOINT rejected_security_row');
                }
            } finally {
                await db.exec('ROLLBACK');
            }
        }
        if (i === 10) {
            // Insert at the exact V03 schema version to exercise a populated additive upgrade.
            await db.query(`INSERT INTO accounting.capacity_accounts
                (account_id,scope,resource_kind,currency,capacity,initial_consumed,consumed,reserved)
                VALUES($1,0,0,'USD',20,0,7.25,1.50)`, [historicalAccount]);
        }
    }
    const historical = (await db.query('SELECT consumed,reserved FROM accounting.capacity_accounts WHERE account_id=$1',
        [historicalAccount])).rows[0];
    assert.equal(Number(historical.consumed), 7.25);
    assert.equal(Number(historical.reserved), 1.50);
    assert.equal((await db.query('SELECT count(*) FROM observability.operational_events')).rows[0].count, 0);
    await db.exec('ALTER INDEX orchestration.scheduled_jobs_work_reference RENAME TO fixture_saved_index');
    assert.equal(await inspectStage(35), false, 'Missing stage index accepted');
    await db.exec('CREATE UNIQUE INDEX scheduled_jobs_work_reference ON orchestration.scheduled_jobs(work_reference)');
    assert.equal(await inspectStage(35), false, 'Unique replacement stage index accepted');
    await db.exec('DROP INDEX orchestration.scheduled_jobs_work_reference; ALTER INDEX orchestration.fixture_saved_index RENAME TO scheduled_jobs_work_reference');
    assert.equal(await inspectStage(35), true, 'Restored stage index rejected');
    await db.exec('ALTER INDEX orchestration.clarification_fallback_from RENAME TO fixture_fallback');
    assert.equal(await inspectStage(35), false, 'Missing fallback index accepted');
    await db.exec("CREATE INDEX clarification_fallback_from ON orchestration.clarification_events ((payload->>'Other'))");
    assert.equal(await inspectStage(35), false, 'Wrong fallback expression accepted');
    await db.exec('DROP INDEX orchestration.clarification_fallback_from; ALTER INDEX orchestration.fixture_fallback RENAME TO clarification_fallback_from');
    assert.equal(await inspectStage(35), true, 'Restored fallback index rejected');
    await db.exec('GRANT UPDATE ON observability.operational_events TO fixture_runtime');
    assert.equal(await inspectStage(35), false, 'Unauthorised update grant accepted');
    await db.exec('REVOKE UPDATE ON observability.operational_events FROM fixture_runtime; SET ROLE fixture_runtime;');
    await db.exec(readFileSync('tests/independent/persistence/v04_operational_schema.sql','utf8'));
    // The latest vocabulary adds AuthorityAllowed while retaining all other V05 row restrictions.
    await db.query('INSERT INTO observability.operational_streams VALUES($1,2)', [securityStream]);
    await db.query(securityRow,[securityStream,1,7,null]);
    for (const [kind,source] of [[0,null],[14,null],[7,securityStream],[13,securityStream],[null,null]])
        await assert.rejects(db.query(securityRow,[securityStream,2,kind,source]), e => e.code === '23514');
    await db.query(securityRow,[securityStream,2,13,null]);
    if (process.argv[3]) {
        // Pipe the real Core settlement replay and adapter decision into the production append and
        // paged read SQL. The independently selected parent/task/workspace are the query inputs.
        const row = JSON.parse(execFileSync('dotnet', [resolve(process.argv[3]), '--stage-audit-evidence'], {encoding:'utf8'}));
        await db.exec('BEGIN');
        try {
            await db.query(statement('INSERT INTO observability.operational_streams'), [row.workspace, 1]);
            await db.query(statement('INSERT INTO observability.operational_events', 18), [row.workspace,1,row.kind,
                row.task,row.eventRun,row.eventJob,1,null,null,null,row.state,null,row.recorded,null,null,null,null,null]);
            const page = statement('SELECT sequence,schema_version');
            // Parameter types match the typed Npgsql command, including its three nullable filters.
            const read = async (workspace,run) => (await db.query(page,
                [workspace,0,row.task,run,null,16],{paramTypes:[2950,20,2950,2950,1184,23]})).rows;
            const actual = await read(row.workspace,row.parent);
            assert.equal(actual.length,1);
            assert.deepEqual([actual[0].kind,actual[0].run_id,actual[0].job_id,actual[0].state],
                ['security-decision',row.parent,row.child,row.state]);
            assert.deepEqual(await read(row.workspace,row.child),[]);
            assert.deepEqual(await read(securityStream,row.parent),[]);
        } finally {
            await db.exec('ROLLBACK');
        }
        console.log('PASS real generated-stage financial replay through parent-scoped PostgreSQL append and paging.');
    }
    await deliverySql(db);
    await checkDispatchAuthoritySql(db);
    await checkIncidentSql(db);
    await healthAndReviewSql(db);
    await checkOperationalQuerySql(db);
    await measureOutboxSql(db);
    console.log('SQL-only PostgreSQL ' + version + ' passed 36 migration boundary states, privilege drift rejection and runtime schema, replay, acknowledgement, expiry, scheduler health, review bindings, incident delivery, scoped membership, snapshot budgets and overlapping job timing contracts.');
} finally {
    await db.close();
}
