import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { pathToFileURL } from 'node:url';

const workspace = '00000000-0000-4000-8000-000000000001';
const actor = '00000000-0000-4000-8000-000000000002';
const neighbor = '00000000-0000-4000-8000-000000000003';
const task = '00000000-0000-4000-8000-000000000004';
const review = '00000000-0000-4000-8000-000000000005';
const reviewStream = '00000000-0000-4000-8000-000000000006';
const annotation = '00000000-0000-4000-8000-000000000007';
const annotationStream = '00000000-0000-4000-8000-000000000008';
const redaction = '00000000-0000-4000-8000-000000000009';
const timestamp = '2026-12-09T00:00:00Z';
const directory = 'src/Confluxor.Persistence.PostgreSql';
const implementation = await readFile(directory + '/PostgreSqlReportingMutationDelivery.cs', 'utf8');
const predicate = implementation.match(/"""\s*(SELECT EXISTS .+?)\s*"""/s)?.[1];
assert(predicate);
const { PGlite } = await import(pathToFileURL(process.argv[2]));

for (const [lineage, file, owner, runtime] of [
    ['legacy', '10__reporting_events.sql', 'orchestrator_test_owner', 'orchestrator_test'],
    ['portable', 'portable.1010__reporting_events.sql', 'fixture_owner', 'fixture_runtime']
]) {
    const pg = await PGlite.create();
    let checks = 0;
    try {
        const version = (await pg.query('show server_version')).rows[0].server_version;
        assert.match(version, /^17\./);
        await pg.exec(`CREATE ROLE ${owner}; CREATE ROLE ${runtime};
            CREATE SCHEMA observability AUTHORIZATION ${owner};
            GRANT USAGE ON SCHEMA observability TO ${runtime};
            SET ROLE ${owner}; SELECT set_config('orchestrix.runtime_role','${runtime}',false)`);
        const ddl = await readFile('src/Orchestrix.Persistence.PostgreSql/Migrations/Sql/' + file, 'utf8');
        // The embedded engine fixes the database name to template1. The native fixture runs the full legacy script.
        await pg.exec(lineage === 'legacy' ? ddl.slice(0, ddl.indexOf('DO $privileges$')) : ddl);
        if (lineage === 'legacy') {
            await pg.exec(`GRANT SELECT, INSERT, DELETE ON observability.reporting_events TO ${runtime}`);
        }
        await pg.exec(`SET ROLE ${runtime}`);

        const payload = (eventId, source) => JSON.stringify({ signal: { actor, task, eventId, source } });
        const reviewed = [workspace, review, 0, reviewStream, 1, timestamp, payload(review, 'human-review')];
        const annotated = [workspace, annotation, 0, annotationStream, 1, timestamp, payload(annotation, 'human-metadata')];
        const marked = [workspace, redaction, 2, task, 1, timestamp, JSON.stringify({ actor })];
        const legacy = [...marked.slice(0, 6), '{}'];
        const insert = (entry) => pg.query('INSERT INTO observability.reporting_events VALUES ($1,$2,$3,$4,$5,$6,$7::jsonb)', entry);
        const expected = async (allowed, entry, subject, recipient, source) => {
            assert.equal((await pg.query(predicate, [...entry, subject, recipient, source])).rows[0].exists, allowed);
            checks++;
        };
        await insert(reviewed);
        await insert(annotated);
        await expected(true, reviewed, task, actor, 'human-review');
        await expected(true, annotated, task, actor, 'human-metadata');
        await expected(false, reviewed, task, actor, 'human-metadata');
        await expected(false, reviewed, task, neighbor, 'human-review');
        await expected(false, reviewed, neighbor, actor, 'human-review');
        await expected(false, [neighbor, ...reviewed.slice(1)], task, actor, 'human-review');
        await expected(false, [...reviewed.slice(0, 4), 2, ...reviewed.slice(5)], task, actor, 'human-review');
        await expected(false, [...reviewed.slice(0, 5), '2026-12-09T00:00:01Z', reviewed[6]], task, actor, 'human-review');
        await expected(false, [...reviewed.slice(0, 6), '{}'], task, actor, 'human-review');
        await insert(legacy);
        await expected(false, legacy, task, actor, null);
        await expected(false, reviewed, task, actor, 'human-review');
        await pg.query('DELETE FROM observability.reporting_events WHERE event_id=$1', [redaction]);
        await insert(marked);
        await expected(true, marked, task, actor, null);
        await expected(false, marked, task, neighbor, null);
        await expected(false, annotated, task, actor, 'human-metadata');
        console.log(`${lineage} PostgreSQL ${version} committed-row predicate: ${checks} passed, 0 failed, 0 skipped.`);
    } finally {
        await pg.close();
    }
}
