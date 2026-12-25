import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import {checkMutationDependencies} from './v04-1-mutation-sql.mjs';
import {checkEngineeringReadSql} from './v04-1-engineering-read-sql.mjs';

// Execute the forward migration on seeded predecessor data in a separate database.
export async function checkBuildLifecycleSchema(PGlite, stages, sql, lifecycleBoundary) {
    const db = new PGlite();
    const id = n => `a0000000-0000-4000-a000-${String(n).padStart(12, '0')}`;
    const [workspace, owner, project, profile, task, run, dispatch, lease, occupancy, consumption] =
        Array.from({length: 10}, (_, index) => id(index + 1));
    const digest = 'a'.repeat(64);
    const rows = async (statement, parameters = []) => (await db.query(statement, parameters, {rowMode: 'array'})).rows;
    try {
        await db.exec("CREATE ROLE fixture_runtime; SET orchestrix.runtime_role='fixture_runtime'; REVOKE ALL ON SCHEMA public FROM PUBLIC;");
        const lifecycle = stages.indexOf('portable.1052__build_execution_lifecycle.sql');
        assert.ok(lifecycle >= 0, 'The Build lifecycle migration must be present');
        for (const stage of stages.slice(0, lifecycle)) await db.exec(sql(stage));
        assert.deepEqual(await rows(lifecycleBoundary, [false]), [[true]]);
        await db.exec(`INSERT INTO orchestration.workspace_membership_events VALUES ('${workspace}','${owner}',1,1,1,NULL,'2026-12-19Z');
            INSERT INTO orchestration.projects VALUES ('${project}','2026-12-19Z');
            INSERT INTO orchestration.tasks VALUES ('${task}','${project}','${task}','2026-12-19Z');
            INSERT INTO orchestration.engineering_projects
                (workspace_id,project_id,owner_id,owner_revision,operation_id,display_name,visibility)
                VALUES ('${workspace}','${project}','${owner}',1,'${id(11)}','Fixture',0);
            INSERT INTO orchestration.engineering_code_profiles VALUES
                ('${workspace}','${project}','${profile}',1,'${owner}','${id(12)}','Fixture','${id(13)}','${digest}');
            INSERT INTO orchestration.engineering_run_intents
                (workspace_id, principal_id, operation_id, project_id, profile_id, profile_revision, task_id, task_revision,
                run_id, mode, repository_id, source_kind, source_policy, execution_policy, request_digest, created_at)
                VALUES ('${workspace}','${owner}','${id(14)}','${project}','${profile}',1,'${task}','revision',
                '${run}',1,'${id(15)}','remote-git','${digest}','${digest}','${digest}','2026-12-19Z');
            INSERT INTO orchestration.scheduled_jobs (job_id, task_key, provider_id, work_reference, work_version, format_version,
                funding, resource_bounds, requested_eligible_at, priority, maximum_claims, enqueued_at,
                state,claims,version,lease_owner,lease_token,lease_epoch,lease_expires_at,dispatch_id,terminal_confirmed,reason,governed)
                VALUES ('${run}','${task}','fixture','fixture','1',1,3,'[]','2026-12-19Z',0,1,'2026-12-19Z',
                4,1,1,'worker','${lease}',1,'2026-12-19Z','${dispatch}',false,10,true);
            INSERT INTO accounting.capacity_accounts (account_id,scope,resource_kind,currency,capacity,initial_consumed,consumed,reserved)
                VALUES ('${occupancy}',0,9,NULL,1,0,0,1), ('${consumption}',0,0,'USD',5,0,1,3);
            INSERT INTO accounting.resource_reservations VALUES ('${run}',1,'${occupancy}',1,1,NULL),
                ('${run}',1,'${consumption}',3,3,NULL);
            INSERT INTO observability.operational_streams VALUES ('${workspace}',2);`);

        const securityDecision = `INSERT INTO observability.operational_events
            (workspace_id,sequence,schema_version,kind,state,reason,observed_at)
            VALUES ('${workspace}',1,1,'security-decision',7,17,'2026-12-19Z')`;
        await assert.rejects(db.exec(securityDecision), {code: '23514'});
        await assert.rejects(db.exec('UPDATE orchestration.scheduled_jobs SET reason=17'), {code: '23514'});
        const before = await rows(`SELECT account_id, capacity, consumed, reserved FROM accounting.capacity_accounts ORDER BY account_id`);
        for (const stage of stages.slice(lifecycle)) await db.exec(sql(stage));
        assert.deepEqual(await rows(lifecycleBoundary, [true]), [[true]]);
        assert.deepEqual(await rows(lifecycleBoundary, [false]), [[false]]);
        assert.deepEqual(await rows(`SELECT account_id, capacity, consumed, reserved FROM accounting.capacity_accounts ORDER BY account_id`), before);
        assert.deepEqual(await rows(`SELECT reservation_class, reserved_amount, held_amount, actual_amount, settlement_basis
            FROM accounting.resource_reservations ORDER BY account_id`), [[1, '1', '1', null, null], [2, '3', '3', null, null]]);
        assert.deepEqual(await rows(`SELECT state, blocked_reason, policy_digest FROM orchestration.engineering_runs`), [[11, 1, null]]);
        assert.deepEqual(await rows(`SELECT dispatch_id, terminal_confirmed, reason FROM orchestration.scheduled_jobs`), [[dispatch, false, 10]]);
        assert.deepEqual(await rows(`SELECT count(*)::int FROM orchestration.engineering_stage_outputs`), [[0]]);
        assert.deepEqual(await rows(`SELECT count(*)::int FROM orchestration.legacy_build_author_adoptions`), [[0]]);
        assert.deepEqual(await rows(`SELECT has_table_privilege('fixture_runtime', 'orchestration.legacy_build_author_adoptions', 'SELECT,INSERT'),
            has_table_privilege('fixture_runtime', 'orchestration.legacy_build_author_adoptions', 'UPDATE,DELETE')`), [[true, false]]);
        await checkAdoptionAdapterSql();

        await db.exec(`SET ROLE fixture_runtime; ${securityDecision}; UPDATE orchestration.scheduled_jobs SET reason=17;`);
        assert.deepEqual(await rows(`SELECT reason FROM orchestration.scheduled_jobs`), [[17]]);
        await assert.rejects(db.exec(`UPDATE orchestration.scheduled_jobs SET reason=18`), {code: '23514'});
        await assert.rejects(db.exec(`UPDATE accounting.resource_reservations SET settlement_basis=2 WHERE held_amount>0`), {code: '23514'});
        await assert.rejects(db.exec(`DELETE FROM orchestration.engineering_runs`), {code: '42501'});
        const attemptInsert = `INSERT INTO orchestration.scheduled_jobs (job_id, task_key, provider_id, work_reference,
            work_version, format_version, funding, resource_bounds, requested_eligible_at, priority, maximum_claims,
            enqueued_at, state, claims, version, lease_owner, lease_token, lease_epoch, lease_expires_at,
            dispatch_id, terminal_confirmed, reason, attempt, step_key)
            SELECT $1, task_key, provider_id, 'build-review-fixture', work_version, format_version, funding,
                resource_bounds, requested_eligible_at, priority, maximum_claims, enqueued_at, $2::smallint,
                CASE WHEN $2::smallint=4 THEN 1 ELSE 0 END, 1, CASE WHEN $2::smallint=4 THEN lease_owner ELSE NULL END,
                CASE WHEN $2::smallint=4 THEN $4::uuid ELSE NULL END, CASE WHEN $2::smallint=4 THEN 1 ELSE NULL END,
                CASE WHEN $2::smallint=4 THEN lease_expires_at ELSE NULL END, CASE WHEN $2::smallint=4 THEN $5::uuid ELSE NULL END,
                false, CASE WHEN $2::smallint=4 THEN 10 ELSE 0 END, $3, 'review-stage'
                FROM orchestration.scheduled_jobs WHERE job_id=$6`;
        await db.query(attemptInsert, [id(16), 4, 1, id(17), id(18), run]);
        await db.query(attemptInsert, [id(19), 0, 2, null, null, run]);
        await assert.rejects(db.query(attemptInsert, [id(20), 0, 3, null, null, run]), {code: '23505'});
        assert.deepEqual(await rows(`SELECT attempt, state FROM orchestration.scheduled_jobs WHERE step_key='review-stage' ORDER BY attempt`), [[1, 4], [2, 0]]);
        await checkHistoricalPreview();
        await checkMutationDependencies(db);
        await checkEngineeringReadSql(db);
        await db.exec('RESET ROLE; DROP INDEX orchestration.scheduled_jobs_build_live_step;');
        assert.deepEqual(await rows(lifecycleBoundary, [true]), [[false]]);
        console.log('Build lifecycle upgrade verified: intact legacy holds, fail-closed run projection, exact reason 17, and schema drift refusal.');
    } finally {
        await db.close();
    }

    async function checkAdoptionAdapterSql() {
        const source = await readFile(new URL('../../../src/Confluxor.Persistence.PostgreSql/PostgreSqlLegacyBuildAuthorAdoption.cs', import.meta.url), 'utf8');
        const statements = [...source.matchAll(/"""\s*([\s\S]*?)\s*"""/g)].map(match => match[1].trim());
        const cases = [
            ['lineage', 'uuid,uuid,text', sql => sql.includes('FROM orchestration.engineering_run_supersessions s')],
            ['pending', 'text,text', sql => sql.includes('work_reference >= $1')],
            ['hold', 'uuid', sql => sql.includes('r.settlement_basis=2 AND r.reserved_amount>0')],
            ['position', 'uuid,text,smallint', sql => sql.startsWith('SELECT state FROM orchestration.engineering_runs')],
            ['insert', 'uuid,uuid,uuid,uuid,uuid,uuid,text,text', sql => sql.startsWith('INSERT INTO orchestration.legacy_build_author_adoptions')],
            ['advance', 'uuid,smallint,smallint,timestamptz,smallint', sql => sql.startsWith('UPDATE orchestration.engineering_runs')]
        ];
        for (const [name, types, select] of cases) {
            const matches = statements.filter(select);
            assert.equal(matches.length, 1, `One adoption ${name} SQL statement`);
            await db.exec(`PREPARE adoption_${name}(${types}) AS ${matches[0]}`);
        }
        console.log('PASS typed legacy-adoption SQL binding and restricted immutable receipt permissions.');
    }

    async function checkHistoricalPreview() {
        const slotAccount = id(21);
        const tokenAccount = id(22);
        const payload = JSON.stringify({Inputs: {Authority: {Scope: {Workspace: workspace}}}});
        await db.exec(`INSERT INTO accounting.capacity_accounts (account_id,scope,resource_kind,capacity,initial_consumed,consumed,reserved)
            VALUES ('${slotAccount}',0,9,8,0,0,8), ('${tokenAccount}',0,5,136,0,0,136);
            INSERT INTO orchestration.clarification_events VALUES ('${id(23)}','${run}',1,5,'${payload}');`);
        for (let i = 0; i < 8; i++) {
            const job = id(24 + 4 * i);
            await db.exec(`INSERT INTO orchestration.scheduled_jobs (job_id,task_key,provider_id,work_reference,work_version,
                format_version,funding,resource_bounds,requested_eligible_at,priority,maximum_claims,enqueued_at,
                state,claims,version,lease_owner,lease_token,lease_epoch,lease_expires_at,dispatch_id,terminal_confirmed,reason,governed)
                VALUES ('${job}','${task}','fixture','personal-provider-qualification:v1','1',1,1,'[]','2026-12-19Z',
                        0,1,'2026-12-19Z',4,1,1,'worker','${id(25 + 4 * i)}',1,'2026-12-19Z','${id(26 + 4 * i)}',false,10,true);
                INSERT INTO orchestration.clarification_events VALUES ('${id(27 + 4 * i)}','${job}',1,5,'${payload}');
                INSERT INTO accounting.resource_reservations (job_id,lease_epoch,account_id,reserved_amount,held_amount,reservation_class)
                VALUES ('${job}',1,'${slotAccount}',1,1,1), ('${job}',1,'${tokenAccount}',17,17,2);`);
        }
        const preview = await readFile(new URL('../../../scripts/postgresql/preview-stranded-build-exposure.sql', import.meta.url), 'utf8');
        const before = await rows('SELECT * FROM accounting.resource_reservations ORDER BY job_id,account_id');
        const balances = await rows('SELECT account_id,consumed,reserved FROM accounting.capacity_accounts ORDER BY account_id');
        await rows("SELECT set_config('confluxor.preview_workspace', $1, false)", [workspace]);
        const result = (await db.exec(preview)).find(value => value.rows.length).rows;
        assert.equal(result.length, 18);
        assert.equal(result.filter(item => item.occupancy_release === '1').length, 8);
        assert.equal(result.filter(item => item.assumed_token_exposure === '17').length, 8);
        assert(result.filter(item => item.job_id === run).every(item => item.retained_hold === item.held_amount));
        assert(result.every(item => item.actual_amount === null));
        await rows("SELECT set_config('confluxor.preview_workspace', $1, false)", [id(101)]);
        assert((await db.exec(preview)).every(value => value.rows.length === 0));
        assert.deepEqual(await rows('SELECT * FROM accounting.resource_reservations ORDER BY job_id,account_id'), before);
        assert.deepEqual(await rows('SELECT account_id,consumed,reserved FROM accounting.capacity_accounts ORDER BY account_id'), balances);
        console.log('Historical dry run verified: eight subscription attempts, metered holds retained, and exact unchanged accounting.');
    }
}
