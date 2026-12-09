import { spawn } from "node:child_process";
import { mkdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { once } from "node:events";

const blocked = process.argv.includes("--record-browser-block");
mkdirSync(".reports", { recursive: true });
const stages = [];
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

async function run(name, command, args, { quiet = false } = {}) {
  const began = Date.now();
  const child = spawn(command, args, {
    env: cleanEnv,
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
const script = (name) => run(name, npm, ["run", name]);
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
  stages.push({
    name: "Playwright functional, accessibility, visual and rendering-cost tests",
    status: "blocked",
    reason: !built
      ? "Production build failed."
      : "Browser process restrictions recorded in docs/implementation-ledger.md.",
  });
} else {
  const canLaunch = await run("browser-preflight", process.execPath, [
    "scripts/browser-preflight.mjs",
  ]);
  if (canLaunch) {
    const engines = JSON.parse(
      readFileSync(".reports/browser-preflight.json", "utf8"),
    );
    const active = engines
      .filter((engine) => engine.available)
      .map((engine) => engine.name);
    for (const engine of engines.filter((engine) => !engine.available)) {
      stages.push({
        name: `Playwright ${engine.name}`,
        status: "blocked",
        reason: "Browser preflight failed. See .reports/browser-preflight.log.",
      });
    }
    if (active.length)
      await run("playwright", process.execPath, [
        playwright,
        "test",
        "--project",
        ...active,
      ]);
  } else {
    stages.push({
      name: "Playwright suites",
      status: "blocked",
      reason: "Browser preflight could not report engine status.",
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
