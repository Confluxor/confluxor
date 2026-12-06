// Exercise the bounded query component in the existing in-memory PostgreSQL engine.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { test } from 'node:test';

const { PGlite } = await import(pathToFileURL(resolve(process.argv[2])));
const code = readFileSync('src/Orchestrix.Persistence.PostgreSql/PostgreSqlWorkspaceRunReader.cs', 'utf8');
const [status, questions] = [...code.matchAll(/"""([\s\S]*?)"""/g)].map(match => match[1]);
const id = number => '00000000-0000-0000-0000-' + String(number).padStart(12, '0');

await test('status and question queries with two workspaces, revocation, cursors and accumulated history', async () => {
    const db = new PGlite();
    const rows = async (sql, args) => (await db.query(sql, args, { rowMode: 'array' })).rows;
    try {
        await db.exec(`
            CREATE SCHEMA orchestration;
            CREATE SCHEMA accounting;
            CREATE TABLE orchestration.tasks(task_key uuid PRIMARY KEY, task_id text);
            CREATE TABLE orchestration.scheduled_jobs(job_id uuid PRIMARY KEY, task_key uuid, state smallint,
                governed boolean, work_reference text);
            CREATE INDEX candidate_state ON orchestration.scheduled_jobs(state,job_id);
            CREATE TABLE orchestration.clarification_events(event_id uuid,job_id uuid,job_version bigint,
                event_kind smallint,payload jsonb, PRIMARY KEY(job_id,job_version));
            CREATE TABLE accounting.settlement_events(job_id uuid,evidence_reference text);
            CREATE INDEX by_job ON accounting.settlement_events(job_id);
        `);
        const owner = id(30), delegate = id(31), workspace = id(40), other = id(41);
        await rows('INSERT INTO orchestration.tasks VALUES($1,$2)', [id(20),id(20)]);
        async function checkpoint(run, version, scope, actor, delegates) {
            const payload = { Inputs: { Authority: { Scope: { Workspace: scope }, Owner: actor, Delegates: delegates } } };
            await rows('INSERT INTO orchestration.clarification_events VALUES($1,$2,$3,0,$4)', [
                id(1000 + 10 * run + version), id(run), version, JSON.stringify(payload)]);
        }
        for (let i = 1; i <= 6; i++) {
            await rows('INSERT INTO orchestration.scheduled_jobs VALUES($1,$2,$3,true,$4)',
                [id(i),id(20),i === 5 ? 5 : 8,i === 6 ? 'v02-stage:internal' : 'run']);
            await checkpoint(i,1,i === 4 ? other : workspace,owner,[delegate]);
        }
        // A new assignment supersedes the earlier delegate.
        await checkpoint(3,2,workspace,owner,[]);
        for (const ref of ['v02-invalid-output:fixture', 'v02-verification-failed:fixture'])
            await rows('INSERT INTO accounting.settlement_events VALUES($1,$2)',[id(5),ref]);
        const query = (actor, after, limit, scope = workspace) =>
            rows(questions, [8,id(after),scope,actor,limit]).then(result => result.map(row => row[0]));
        const checkpointFlags = async (run, completed, failed) =>
            (await rows(status,[id(run),completed,failed])).map(row => [row[0],row[4],row[5]]);
        for (const history of [0, 1000]) {
            if (history) {
                await db.exec(`INSERT INTO orchestration.scheduled_jobs
                    SELECT md5(n::text)::uuid,'${id(20)}',5,true,'archived' FROM generate_series(1,1000) n;
                    INSERT INTO orchestration.clarification_events
                    SELECT job_id,job_id,1,5,'{}' FROM orchestration.scheduled_jobs WHERE work_reference='archived';
                    ANALYZE;`);
            }
            assert.deepEqual(await query(owner,0,10), [id(1),id(2),id(3)]);
            assert.deepEqual(await query(delegate,0,10), [id(1),id(2)]);
            assert.deepEqual(await query(owner,1,1), [id(2)]);
            assert.deepEqual(await query(owner,3,2), []);
            assert.deepEqual(await query(owner,0,10,other), [id(4)]);
            assert.deepEqual(await query(id(32),0,10), []);
            assert.deepEqual(await checkpointFlags(3,true,true), [[id(1031),false,false]]);
            assert.deepEqual(await checkpointFlags(5,true,true), [[id(1051),true,true]]);
            assert.deepEqual(await checkpointFlags(5,true,false), [[id(1051),true,false]]);
            assert.deepEqual(await checkpointFlags(5,false,false), [[id(1051),false,false]]);
            assert.deepEqual(await checkpointFlags(7,true,true), []);
        }
    } finally { await db.close(); }
});
