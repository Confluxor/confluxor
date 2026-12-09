import assert from "node:assert/strict";
import { existsSync, realpathSync, statSync } from "node:fs";
import { tmpdir } from "node:os";
import { test } from "node:test";
import {
  browserCoverage,
  browserResult,
} from "../../scripts/browser-coverage.mjs";
import { withFirefoxLaunch } from "../../scripts/firefox-launch.mjs";

const engines = [
  { name: "chromium", available: true },
  { name: "firefox", available: true },
  { name: "webkit", available: true },
];
const stats = { expected: 103, unexpected: 0, flaky: 0, skipped: 0 };

test("a missing engine keeps all of its mandatory cases visibly blocked", () => {
  const coverage = browserCoverage(
    engines.map((engine) =>
      engine.name === "firefox" ? { ...engine, available: false } : engine,
    ),
  );
  assert.deepEqual(
    coverage.available.map(({ name }) => name),
    ["chromium", "webkit"],
  );
  assert.deepEqual(
    coverage.blocked.map(({ name }) => name),
    ["firefox"],
  );
  assert.equal(coverage.status, "blocked");
  assert.equal(coverage.blockedTests, 25);
  assert.deepEqual(browserResult({ ...stats, expected: 78 }, coverage), {
    passed: 78,
    failed: 0,
    skipped: 0,
    blocked: 25,
    passedAllRunnable: true,
  });
});

test("preflight rejects omitted or duplicate mandatory browser results", () => {
  assert.throws(
    () => browserCoverage(engines.slice(0, 2)),
    /mandatory browser/,
  );
  assert.throws(
    () => browserCoverage([engines[0], engines[0], engines[2]]),
    /mandatory browser/,
  );
});

test("browser result requires all selected cases to pass without skips or flaky results", () => {
  const coverage = browserCoverage(engines);
  assert.equal(coverage.status, "passed");
  assert.equal(browserResult(stats, coverage).passedAllRunnable, true);
  for (const incomplete of [
    { ...stats, expected: 102 },
    { ...stats, expected: 102, skipped: 1 },
    { ...stats, expected: 102, flaky: 1 },
    { ...stats, expected: 102, unexpected: 1 },
  ]) {
    assert.equal(browserResult(incomplete, coverage).passedAllRunnable, false);
  }
  assert.throws(() => browserResult(undefined, coverage), /valid test counts/);
});

test("Firefox probes own canonical private directories and clean up after launch failure", async () => {
  const inherited = process.env.TMPDIR;
  let root;
  await assert.rejects(
    withFirefoxLaunch("isolated-app-data", {}, async ({ env }) => {
      root = env.TMPDIR;
      assert.equal(realpathSync(root), root);
      if (process.platform !== "win32") {
        assert.equal(tmpdir(), root);
        for (const path of [root, env.MOZ_APP_DATA, env.MOZ_LOCAL_APP_DATA]) {
          const info = statSync(path);
          assert.equal(info.uid, process.getuid());
          assert.equal(info.mode & 0o777, 0o700);
        }
      }
      throw new Error("synthetic launch failure");
    }),
    /synthetic launch failure/,
  );
  assert.equal(process.env.TMPDIR, inherited);
  assert.equal(existsSync(root), false);
});
