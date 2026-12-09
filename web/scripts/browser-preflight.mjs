import { mkdirSync, writeFileSync, realpathSync, statSync } from "node:fs";
import { release, tmpdir } from "node:os";
import { chromium, firefox, webkit } from "@playwright/test";
import { browserCoverage } from "./browser-coverage.mjs";
import { withFirefoxLaunch } from "./firefox-launch.mjs";

async function probe(engine, mode = "default") {
  const name = engine.name();
  const options = { timeout: 10_000 };
  let version;
  const launch = async (settings) => {
    const browser = await engine.launch(settings);
    try {
      version = browser.version();
    } finally {
      await browser.close();
    }
  };
  try {
    if (mode === "default") await launch(options);
    else await withFirefoxLaunch(mode, options, launch);
    console.log(`${name} ${version} started [${mode}]`);
    return { mode, available: true, version };
  } catch (error) {
    console.error(`${name} [${mode}]: ${error.message}`);
    return { mode, available: false, error: error.message };
  }
}

async function probeFirefox() {
  if (process.platform !== "darwin") return [await probe(firefox)];

  const inherited = tmpdir();
  try {
    const canonical = realpathSync(inherited);
    const info = statSync(canonical);
    console.log(
      `Firefox host Darwin ${release()}, executable ${firefox.executablePath()}`,
    );
    console.log(
      `Inherited TMPDIR ${inherited}, resolves to ${canonical}, mode ${(info.mode & 0o777).toString(8)}, owner matches caller ${info.uid === process.getuid()}`,
    );
  } catch (error) {
    console.error(`Inherited temporary directory inspection: ${error.message}`);
  }

  const attempts = [await probe(firefox, "isolated-app-data")];
  if (
    !attempts[0].available &&
    attempts[0].error?.includes("Could not find profile folder")
  ) {
    attempts.push(await probe(firefox, "canonical-temp"));
  }
  return attempts;
}

const engines = [];
for (const engine of [chromium, firefox, webkit]) {
  const name = engine.name();
  const attempts =
    name === "firefox" ? await probeFirefox() : [await probe(engine)];
  const selected = attempts.at(-1);
  engines.push({
    name,
    available: selected.available,
    selectedMode: selected.mode,
    attempts,
  });
}

mkdirSync(".reports/prelaunch", { recursive: true });
writeFileSync(
  ".reports/prelaunch/browser-preflight.json",
  JSON.stringify(engines, null, 2) + "\n",
);
const coverage = browserCoverage(engines);
if (coverage.status === "blocked") {
  console.error(
    `Browser preflight blocked: ${coverage.blocked.map(({ name }) => name).join(", ")} (${coverage.blockedTests} mandatory tests).`,
  );
  process.exitCode = 1;
}
