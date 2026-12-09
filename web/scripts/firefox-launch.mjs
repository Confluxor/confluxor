import { mkdirSync, mkdtempSync, realpathSync, rmSync } from "node:fs";
import { join } from "node:path";

/** @param {"canonical-temp" | "isolated-app-data"} mode
 * @param {import("@playwright/test").LaunchOptions} options
 * @param {(options: import("@playwright/test").LaunchOptions) => Promise<void>} launch
 */
export async function withFirefoxLaunch(mode, options, launch) {
  mkdirSync(".reports/prelaunch", { recursive: true });
  const root = mkdtempSync(join(realpathSync(".reports/prelaunch"), "ff-"));
  const previousTmp = process.env.TMPDIR;
  try {
    // Playwright's Node launcher calls os.tmpdir() before spawning Firefox.
    process.env.TMPDIR = root;
    const env = { ...process.env, ...options.env, TMPDIR: root };
    if (mode === "isolated-app-data") {
      env.MOZ_APP_DATA = join(root, "app");
      env.MOZ_LOCAL_APP_DATA = join(root, "cache");
      for (const path of [env.MOZ_APP_DATA, env.MOZ_LOCAL_APP_DATA])
        mkdirSync(path, { mode: 0o700 });
    }
    await launch({ ...options, env });
  } finally {
    if (previousTmp === undefined) delete process.env.TMPDIR;
    else process.env.TMPDIR = previousTmp;
    rmSync(root, { recursive: true, force: true });
  }
}
