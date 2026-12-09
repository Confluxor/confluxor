import { spawn } from "node:child_process";
import { mkdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { once } from "node:events";
import {
  browserCoverage,
  browserResult,
  mandatoryBrowserTests,
} from "./browser-coverage.mjs";

const propose = process.argv.includes("--propose-visuals");
const blocked = process.argv.includes("--record-browser-block");
mkdirSync(".reports/prelaunch", { recursive: true });
const stages = [];
let browserTests;
for (const file of ["playwright.json", "browser-preflight.json"]) {
  if (!blocked || file !== "browser-preflight.json")
    rmSync(`.reports/prelaunch/${file}`, { force: true });
}
const reportFile = ".reports/prelaunch/verify";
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
  const log = `.reports/prelaunch/${name.replaceAll(":", "-")}.log`;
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
  const ok = await run(name, npm, ["run", name]);
  const expected = { unit: 25, "test:publication": 7 }[name];
  if (!ok || !expected) return ok;
  const stage = stages.at(-1);
  const tap = readFileSync(stage.log, "utf8");
  const counts = Object.fromEntries(
    [
      ...tap.matchAll(/^# (tests|pass|fail|cancelled|skipped|todo) (\d+)$/gm),
    ].map(([, key, value]) => [key, Number(value)]),
  );
  stage.tests = counts;
  if (
    counts.tests !== expected ||
    counts.pass !== expected ||
    ["fail", "cancelled", "skipped", "todo"].some((key) => counts[key] !== 0)
  ) {
    stage.status = "failed";
    stage.reason = `The required ${expected} cases must all pass with no skipped or incomplete tests.`;
    return false;
  }
  return true;
}
for (const name of ["typecheck", "lint", "format:check", "lock", "unit"])
  await script(name);
await run(
  "deployment-contracts",
  process.env.PYTHON ?? (process.platform === "win32" ? "python" : "python3"),
  ["-B", "scripts/strict-unittest.py", "deployment", "24"],
);
await run(
  "visual-receipts",
  process.env.PYTHON ?? (process.platform === "win32" ? "python" : "python3"),
  ["-B", "scripts/strict-unittest.py", "tests/receipts", "3"],
);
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
      : "Native browser launch is restricted in this managed environment. Probes were not repeated. A native reference run is required.",
  });
} else {
  await run("browser-preflight", process.execPath, [
    "scripts/browser-preflight.mjs",
  ]);
  const preflight = stages.at(-1);
  let coverage;
  try {
    const engines = JSON.parse(
      readFileSync(".reports/prelaunch/browser-preflight.json", "utf8"),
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
    if (propose && projects.includes("chromium")) {
      await run(
        "propose-visuals",
        process.execPath,
        [
          playwright,
          "test",
          "tests/visual",
          "--project=chromium",
          "--update-snapshots=missing",
        ],
        { env },
      );
    }
    await run(
      "playwright",
      process.execPath,
      [playwright, "test", "--project", ...projects],
      { env },
    );
    const playwrightStage = stages.at(-1);
    try {
      const result = JSON.parse(
        readFileSync(".reports/prelaunch/playwright.json", "utf8"),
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
