// Run with an independently selected PGlite module. This exercises SQL and role
// privileges in process. It supplies no native Npgsql or concurrency evidence.
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { randomUUID } from "node:crypto";
import { pathToFileURL } from "node:url";

process.on("uncaughtException", () => {
    console.error("guardrail-sql category=invariant-or-runtime-failure");
    process.exit(1);
});

const { PGlite } = await import(pathToFileURL(process.argv[2]));
const folder = new URL("../../../src/Orchestrix.Persistence.PostgreSql/Migrations/Sql/", import.meta.url);
const source = await readFile(new URL("../../PostgreSqlGuardrailExceptions.cs", folder), "utf8");
const expirySql = source.split('"""').map(part => part.trim()).find(
    sql => sql.startsWith("INSERT INTO observability.guardrail_exception_events") &&
        sql.includes("SELECT active.workspace_id"));
const fixture = await readFile(new URL("./V06GuardrailRevocation/Program.cs", import.meta.url), "utf8");
const invalidBinding = /binding = "([0-9a-f]+)"/.exec(fixture)[1];
const validBinding = "a".repeat(64);
const writeSql = `INSERT INTO observability.guardrail_exception_events
    (workspace_id,request_id,actor_id,rule_id,operation_id,policy_version,kind,grant_id,binding,recorded_at,expires_at)
    VALUES ($1,$2,$3,'isolated-diagnostic','read-fixture-marker',1,$4,$2,$5,$6,$7)`;
let passed = 0;
for (const [lineage, file] of [["legacy", "16__guardrail_exception_events.sql"],
                              ["portable", "portable.1016__guardrail_exception_events.sql"]]) {
    const db = new PGlite();
    const check = (name, condition) => {
        assert.ok(condition, name);
        console.log(`guardrail-sql lineage=${lineage} invariant=${name} outcome=passed`);
        passed++;
    };
    try {
        await db.exec(`
            CREATE SCHEMA observability;
            CREATE ROLE orchestrator_test;
            CREATE ROLE orchestrix_test;
        `);
        // PGlite uses a single connected database. Supply only the legacy role
        // chooser's fixture database identity, leaving the table DDL untouched.
        const original = await readFile(new URL(file, folder), "utf8");
        const sql = lineage === "legacy" ?
            original.replace("CASE current_database()", "CASE 'engineering_orchestrator_test'::text") : original;
        await db.exec("SET orchestrix.runtime_role = 'orchestrix_test';" + sql);
        const login = lineage === "legacy" ? "orchestrator_test" : "orchestrix_test";
        await db.exec(`GRANT USAGE ON SCHEMA observability TO ${login}; SET ROLE ${login};`);
        const workspace = randomUUID(), actor = randomUUID(), restored = randomUUID(), expired = randomUUID();
        const start = "2026-12-08T09:00:00Z", early = "2026-12-08T09:01:00Z", expiry = "2026-12-08T09:02:00Z";
        try {
            await db.query(writeSql, [workspace, randomUUID(), actor, 1, invalidBinding, start, expiry]);
            assert.fail("guardrail-binding-check");
        } catch (error) {
            check("guardrail-binding-check", error.code === "23514");
            console.log(`guardrail-sql lineage=${lineage} category=postgresql sqlstate=23514 commit=rollback`);
        }
        await db.query(writeSql, [workspace, restored, actor, 2, validBinding, start, expiry]);
        await db.query(writeSql, [workspace, restored, actor, 5, validBinding, early, expiry]);
        await db.query(writeSql, [workspace, expired, actor, 2, validBinding, start, expiry]);
        const counts = await db.query(expirySql, [workspace, expiry, 128, "isolated-diagnostic", "read-fixture-marker"]);
        const repeated = await db.query(expirySql, [workspace, expiry, 128, null, null]);
        check("expiry-does-not-replace-early-restoration", counts.affectedRows === 1 && repeated.affectedRows === 0);
        const evidence = await db.query(`SELECT count(*)::int AS total,
            count(*) FILTER (WHERE recorded_at < expires_at)::int AS early
            FROM observability.guardrail_exception_events WHERE kind=5 AND request_id=grant_id`);
        check("distinct-early-and-expired-restorations", evidence.rows[0].total === 2 && evidence.rows[0].early === 1);
        const rights = await db.query(`SELECT has_table_privilege(current_user,'observability.guardrail_exception_events','SELECT')
            AND has_table_privilege(current_user,'observability.guardrail_exception_events','INSERT')
            AND NOT has_table_privilege(current_user,'observability.guardrail_exception_events','UPDATE,DELETE,TRUNCATE') AS private`);
        check("runtime-append-only", rights.rows[0].private === true);
    } finally {
        await db.close();
    }
}
console.log(`guardrail-sql passed=${passed} failed=0 skipped=0`);
