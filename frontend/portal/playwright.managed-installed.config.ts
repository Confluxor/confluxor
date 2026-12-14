import { defineConfig } from '@playwright/test';

export default defineConfig({
  testDir: './tests',
  testMatch: 'managed-engineering.installed.ts',
  workers: 1,
  retries: 0,
  timeout: 45_000,
  reporter: 'list',
  use: {
    browserName: 'webkit', ignoreHTTPSErrors: false, serviceWorkers: 'block',
    trace: 'off', screenshot: 'off', video: 'off',
  },
});
