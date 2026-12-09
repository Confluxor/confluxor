import { defineConfig } from "@playwright/test";

const port = Number(process.env.ORCHESTRIX_PORT ?? 4175);
const base = process.env.ORCHESTRIX_BASE_PATH ?? "/";
const origin = `http://127.0.0.1:${port}`;
export default defineConfig({
  testDir: "tests",
  testMatch: "**/*.spec.ts",
  fullyParallel: true,
  workers: 2,
  retries: 0,
  forbidOnly: true,
  updateSnapshots: "none",
  outputDir: ".reports/prelaunch/playwright-results",
  snapshotPathTemplate: `{testDir}/visual/refined-hybrid-v1-portal/${process.platform}-${process.arch}/{arg}{ext}`,
  reporter: [
    ["list"],
    ["json", { outputFile: ".reports/prelaunch/playwright.json" }],
    [
      "html",
      { outputFolder: ".reports/prelaunch/playwright-html", open: "never" },
    ],
    ["junit", { outputFile: ".reports/prelaunch/playwright.xml" }],
  ],
  use: {
    baseURL: origin + base,
    viewport: { width: 1440, height: 900 },
    deviceScaleFactor: 1,
    locale: "en-GB",
    timezoneId: "UTC",
    colorScheme: "light",
    reducedMotion: "reduce",
    trace: "retain-on-failure",
    screenshot: "only-on-failure",
  },
  projects: [
    { name: "chromium", use: { browserName: "chromium" } },
    {
      name: "firefox",
      testMatch: "**/browser/**/*.spec.ts",
      use: { browserName: "firefox" },
    },
    {
      name: "webkit",
      testMatch: "**/browser/**/*.spec.ts",
      // Playwright's WebKit screenshotter inserts a temporary inline stylesheet.
      // Retained failure traces still contain screencast frames.
      use: { browserName: "webkit", screenshot: "off" },
    },
  ],
  webServer: [
    {
      command: "node scripts/serve.mjs",
      url: origin + base,
      timeout: 15_000,
      reuseExistingServer: false,
      env: { ORCHESTRIX_PORT: String(port) },
    },
    {
      command:
        "node scripts/astro.mjs build --outDir .reports/prelaunch/public-dist && node scripts/serve.mjs",
      url: `http://127.0.0.1:${port + 1}/`,
      timeout: 30_000,
      reuseExistingServer: false,
      env: {
        ORCHESTRIX_PORT: String(port + 1),
        ORCHESTRIX_PUBLICATION: "public-prelaunch",
        ORCHESTRIX_SERVE_DIR: ".reports/prelaunch/public-dist",
      },
    },
  ],
});
