import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { mkdirSync, mkdtempSync, readFileSync, rmSync } from "node:fs";
import { join } from "node:path";
import { test } from "node:test";
import { checkOutput } from "../../scripts/check-output.mjs";
import { resolvePublication } from "../../src/config/publication.mjs";
import { cleanRelease } from "./release-fixture.mjs";

function build(input) {
  mkdirSync(".reports", { recursive: true });
  const directory = mkdtempSync(".reports/publication-");
  const env = Object.fromEntries(
    Object.entries(process.env).filter(
      ([key]) => !key.startsWith("ORCHESTRIX_"),
    ),
  );
  const args = ["scripts/astro.mjs", "build", "--outDir", directory];
  const result = spawnSync(process.execPath, args, {
    encoding: "utf8",
    env: { ...env, ...input },
  });
  return {
    ...result,
    directory,
    remove: () => rmSync(directory, { recursive: true, force: true }),
  };
}

test("explicit public mode with missing release authority fails the real build", () => {
  const result = build({ ORCHESTRIX_PUBLICATION: "public-release" });
  try {
    assert.notEqual(result.status, 0);
    assert.match(
      result.stderr + result.stdout,
      /Public build requires the approved V1 tag and revision/,
    );
  } finally {
    result.remove();
  }
});
test("pre-release ignores canonical input and hides downloads in actual output", () => {
  const input = { ...cleanRelease, ORCHESTRIX_PUBLICATION: "pre-release" };
  const result = build(input);
  try {
    assert.equal(result.status, 0, result.stderr + result.stdout);
    checkOutput(result.directory, resolvePublication(input));
    assert.match(
      readFileSync(join(result.directory, "releases/index.html"), "utf8"),
      /Orchestrix V1 is pending public release approval/,
    );
  } finally {
    result.remove();
  }
});
test("approved fixture builds static metadata and links under a GitHub Pages-style subpath", () => {
  const input = {
    ...cleanRelease,
    ORCHESTRIX_BASE_PATH: "/orchestrix/",
    ORCHESTRIX_CANONICAL_URL: "https://release-fixture.example.org/orchestrix/",
  };
  const result = build(input);
  try {
    assert.equal(result.status, 0, result.stderr + result.stdout);
    checkOutput(result.directory, resolvePublication(input));
    const page = readFileSync(join(result.directory, "index.html"), "utf8");
    assert.match(page, /type="application\/ld\+json"/);
    assert.match(
      page,
      /property="og:image" content="https:\/\/release-fixture\.example\.org\/orchestrix\/images\/share\.png"/,
    );
    assert.doesNotMatch(page, /View private source/);
  } finally {
    result.remove();
  }
});
