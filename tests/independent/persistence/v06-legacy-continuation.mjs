// Exercise the immutable legacy SQL with the runner's real transaction-local binding statement.
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { pathToFileURL } from "node:url";

const { PGlite } = await import(pathToFileURL(process.argv[2]));
const db = new PGlite();
const persistence = new URL("../../../src/Orchestrix.Persistence.PostgreSql/", import.meta.url);
const source = await readFile(new URL("Migrations/PostgreSqlMigrationSession.cs", persistence), "utf8");
const migration = await readFile(new URL("Migrations/Sql/19__draft_publication_continuations.sql", persistence), "utf8");
const statement = source.match(/Command\("(SELECT pg_catalog\.set_config\('orchestrix\.runtime_role', \$1, true\))"\)/)?.[1];
assert.ok(statement);

try {
    await db.exec("CREATE ROLE orchestrator_test; CREATE SCHEMA orchestration; CREATE TABLE orchestration.draft_publication_intents (digest text PRIMARY KEY);");
    await assert.rejects(() => db.transaction(tx => tx.exec(migration)), {code: "42704"});
    const afterFailure = await db.query("SELECT to_regclass('orchestration.draft_publication_continuations') IS NULL AS rolled_back;");
    assert.equal(afterFailure.rows[0].rolled_back, true);
    await db.transaction(async tx => {
        await tx.query(statement, ["orchestrator_test"]);
        await tx.exec(migration);
    });
    const privilege = await db.query(`SELECT
        has_table_privilege('orchestrator_test','orchestration.draft_publication_continuations','SELECT') AS read,
        has_table_privilege('orchestrator_test','orchestration.draft_publication_continuations','INSERT') AS add,
        has_table_privilege('orchestrator_test','orchestration.draft_publication_continuations','UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER') AS change,
        current_setting('orchestrix.runtime_role',true) AS residual`);
    assert.deepEqual(privilege.rows, [{read: true, add: true, change: false, residual: ""}]);
    console.log("Legacy continuation SQL: 3 passed, 0 failed, 0 skipped.");
} finally {
    await db.close();
}
