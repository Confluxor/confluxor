import { spawn } from "node:child_process";
import { mkdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { once } from "node:events";
import {
  browserCoverage,
  browserResult,
  mandatoryBrowserTests,
} from "./browser-coverage.mjs";

import { qualifyNodeCases } from "./node-acceptance.mjs";
import mandatoryNodeCases from "../tests/mandatory-node-cases.json" with { type: "json" };

const blocked = process.argv.includes("--record-browser-block");
mkdirSync(".reports", { recursive: true });
const stages = [];
let browserTests;
for (const file of ["playwright.json", "browser-preflight.json"]) {
  rmSync(`.reports/${file}`, { force: true });
}
const reportFile = ".reports/verify";
const start = Date.now();
const cleanEnv = Object.fromEntries(
  Object.entries(process.env).filter(
    ([name]) => !name.startsWith("ORCHESTRIX_"),
  ),
);
const npm = process.platform === "win32" ? "npm.cmd" : "npm";

async function run(
  name,
  command,
  args,
  { quiet = false, env = cleanEnv } = {},
) {
  const began = Date.now();
  const child = spawn(command, args, {
    env,
    stdio: ["ignore", "pipe", "pipe"],
    shell: process.platform === "win32" && command === npm,
  });
  const output = [];
  for (const stream of [child.stdout, child.stderr]) {
    stream.on("data", (chunk) => {
      output.push(chunk);
      if (!quiet)
        (stream === child.stdout ? process.stdout : process.stderr).write(
          chunk,
        );
    });
  }
  let code;
  let error;
  try {
    [code] = await once(child, "close");
  } catch (reason) {
    error = reason.message;
    code = 1;
  }
  const log = `.reports/${name.replaceAll(":", "-")}.log`;
  writeFileSync(log, Buffer.concat(output));
  stages.push({
    name,
    status: code === 0 ? "passed" : "failed",
    exit: code,
    durationMs: Date.now() - began,
    log,
    error,
  });
  return code === 0;
}
async function script(name) {
  const succeeded = await run(name, npm, ["run", name]);
  if (!Object.hasOwn(mandatoryNodeCases, name)) return succeeded;
  const stage = stages.at(-1);
  try {
    stage.tests = qualifyNodeCases(
      readFileSync(stage.log, "utf8"),
      mandatoryNodeCases[name],
    );
  } catch (error) {
    stage.status = "failed";
    stage.reason = error.message;
  }
  return stage.status === "passed";
}
for (const name of ["typecheck", "lint", "format:check", "lock", "unit"])
  await script(name);
await run("audit", npm, ["audit", "--json", "--audit-level=low"], {
  quiet: true,
});
await run("registry-signatures", npm, ["audit", "signatures", "--json"], {
  quiet: true,
});
const built = await script("build");
if (built) {
  await script("output:check");
  await script("test:publication");
} else {
  stages.push({
    name: "static output and publication",
    status: "blocked",
    reason: "Production build failed.",
  });
}

const playwright = "node_modules/@playwright/test/cli.js";
if (!built || blocked) {
  browserTests = {
    passed: 0,
    failed: 0,
    skipped: 0,
    blocked: mandatoryBrowserTests,
  };
  stages.push({
    name: "Playwright functional, accessibility, visual and rendering-cost tests",
    status: "blocked",
    reason: !built
      ? "Production build failed."
      : "Browser process restrictions recorded in docs/implementation-ledger.md.",
  });
} else {
  await run("browser-preflight", process.execPath, [
    "scripts/browser-preflight.mjs",
  ]);
  const preflight = stages.at(-1);
  let coverage;
  try {
    const engines = JSON.parse(
      readFileSync(".reports/browser-preflight.json", "utf8"),
    );
    coverage = browserCoverage(engines);
    if (preflight.exit !== Number(coverage.status === "blocked")) {
      throw new Error("Preflight exit and per-engine report disagree.");
    }
    preflight.engines = engines;
    preflight.blockedTests = coverage.blockedTests;
    preflight.status = coverage.status;
    if (coverage.status === "blocked") {
      preflight.reason =
        coverage.blocked.map(({ name }) => name).join(", ") +
        ` unavailable (${coverage.blockedTests} mandatory tests). See ${preflight.log}.`;
    }
  } catch (error) {
    coverage = undefined;
    preflight.status = "failed";
    preflight.reason = error.message;
  }
  if (coverage?.available.length) {
    const projects = coverage.available.map(({ name }) => name);
    const firefox = coverage.available.find(({ name }) => name === "firefox");
    const env = { ...cleanEnv };
    if (firefox) env.ORCHESTRIX_FIREFOX_LAUNCH_MODE = firefox.selectedMode;
    await run(
      "playwright",
      process.execPath,
      [playwright, "test", "--project", ...projects],
      { env },
    );
    const playwrightStage = stages.at(-1);
    try {
      const result = JSON.parse(
        readFileSync(".reports/playwright.json", "utf8"),
      );
      browserTests = browserResult(result.stats, coverage);
      if (!browserTests.passedAllRunnable) {
        playwrightStage.status = "failed";
        playwrightStage.reason = `Required ${coverage.runnableTests} passing tests in available engines with zero failures or skips.`;
      } else if (
        playwrightStage.status === "passed" &&
        coverage.status === "blocked"
      ) {
        playwrightStage.status = "blocked";
        playwrightStage.reason = `${browserTests.passed} tests passed in available engines, ${browserTests.blocked} blocked.`;
      }
    } catch (error) {
      playwrightStage.status = "failed";
      playwrightStage.reason = error.message;
    }
  } else {
    browserTests = {
      passed: 0,
      failed: 0,
      skipped: 0,
      blocked: mandatoryBrowserTests,
    };
    stages.push({
      name: "Playwright suites",
      status: "blocked",
      reason: "No mandatory browser reported ready.",
    });
  }
}
const report = {
  publication: "private-preview",
  startedAt: new Date(start).toISOString(),
  durationMs: Date.now() - start,
  node: process.version,
  os: `${process.platform}-${process.arch}`,
  stages,
  browserTests,
};
writeFileSync(reportFile + ".json", JSON.stringify(report, null, 2) + "\n");
const status = stages
  .map(
    (stage) =>
      `${stage.status.toUpperCase()} ${stage.name}${stage.reason ? " — " + stage.reason : ""}`,
  )
  .join("\n");
writeFileSync(reportFile + ".txt", status + "\n");
console.log(status);
process.exitCode = stages.some((stage) => stage.status !== "passed") ? 1 : 0;
