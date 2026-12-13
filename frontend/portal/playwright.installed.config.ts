import { defineConfig } from '@playwright/test';

// Separate from the synthetic browser suite. The native harness supplies an existing
// disposable installation and its exact CA before Playwright starts.
export default defineConfig({
  testDir: './tests',
  testMatch: 'installed-reporting.native.ts',
  workers: 1,
  retries: 0,
  timeout: 25_000,
  reporter: 'list',
  use: { ignoreHTTPSErrors: false, trace: 'off', screenshot: 'off', video: 'off' },
});
