// Exercise actual migration and statement text in a disposable PostgreSQL WASM engine.
import assert from "node:assert/strict";
import { randomUUID } from "node:crypto";
import { readFile } from "node:fs/promises";
import { pathToFileURL } from "node:url";

const { PGlite } = await import(pathToFileURL(process.argv[2]));
const persistence = new URL("../../../src/Orchestrix.Persistence.PostgreSql/", import.meta.url);
const read = name => readFile(new URL(name, persistence), "utf8");
const migrations = name => read("Migrations/Sql/" + name);
const statement = (content, first) => {
    const sql = content.split('"""').map(part => part.trim()).find(part => part.startsWith(first));
    assert.ok(sql);
    return sql;
};

let checks = 0;
function exact(actual, expected) {
    assert.deepEqual(actual, expected);
    ++checks;
}

const storageSql = await read("PostgreSqlSchedulingStorage.cs");
const writeJob = statement(storageSql, "INSERT INTO orchestration.scheduled_jobs");
const verifyUse = statement(await read("PostgreSqlGuardrailExceptions.cs"), "SELECT EXISTS (\n              SELECT FROM observability.guardrail_exception_events used");
const db = new PGlite();
try {
    await db.exec("CREATE ROLE orchestrix_test; SET orchestrix.runtime_role = 'orchestrix_test';");
    for (const name of ["portable.1001__initial_schemas.sql", "portable.1002__execution_persistence.sql",
        "portable.1003__durable_scheduling_accounting.sql", "portable.1004__clarification.sql",
        "portable.1016__guardrail_exception_events.sql"]) {
        await db.exec(await migrations(name));
    }
    const instant = "2026-01-01T00:00:00Z";
    const work = [randomUUID(), "synthetic", null, "fixture", "fixture", "v1", 4, "[]",
        instant, 0, 3, instant, instant, 0, 0, 1, null, null, null, null, null, false, 0, false];
    // The Batch 3 fixture created no task. The provider capacity rows cannot
    // make this SELECT return a row or allow an application COMMIT.
    exact((await db.query(writeJob, work)).affectedRows, 0);
    await db.exec(`INSERT INTO orchestration.tasks (task_key,task_id,project_id,registered_at)
        VALUES (gen_random_uuid(),'synthetic',NULL,statement_timestamp());`);
    exact((await db.query(writeJob, work)).affectedRows, 1);

    const workspace = randomUUID(), actor = randomUUID(), grant = randomUUID(), use = randomUUID();
    const binding = "a".repeat(64);
    const data = [workspace, use, grant, actor, 1, "isolated-diagnostic", "read-fixture-marker", binding];
    const insert = `INSERT INTO observability.guardrail_exception_events
        (workspace_id,request_id,grant_id,actor_id,policy_version,rule_id,operation_id,binding,kind,recorded_at,expires_at)
        VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,statement_timestamp(),
            statement_timestamp() + make_interval(secs => $10))`;
    const check = async (expected, inputs = data) => {
        const { rows } = await db.query(verifyUse, inputs);
        exact(rows[0].exists, expected);
    };
    await db.query(insert, [workspace, randomUUID(), grant, actor, ...data.slice(4), 2, 300]);
    await check(false);
    await db.query(insert, [...data, 3, 300]);
    await check(true);
    await check(false, [workspace, use, grant, randomUUID(), ...data.slice(4)]);
    await check(false, [...data.slice(0, 7), "b".repeat(64)]);
    await db.query(insert, [workspace, grant, grant, actor, ...data.slice(4), 5, 300]);
    await check(false);
    const expired = randomUUID(), expiredUse = randomUUID();
    await db.query(insert, [workspace, randomUUID(), expired, actor, ...data.slice(4), 2, -1]);
    await db.query(insert, [workspace, expiredUse, expired, actor, ...data.slice(4), 3, -1]);
    await check(false, [workspace, expiredUse, expired, actor, ...data.slice(4)]);
} catch (error) {
    // Record bounded provenance and omit query text, parameters and runtime dumps.
    console.error("Residual SQL check failed", error.code ?? error.name);
    process.exitCode = 1;
} finally {
    await db.close();
}
if (!process.exitCode) console.log(`V06 residual SQL: ${checks} passed, 0 failed, 0 skipped.`);
