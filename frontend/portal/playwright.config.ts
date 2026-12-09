import { defineConfig, devices } from '@playwright/test';
if (process.env.ORCHESTRIX_V061_OWNER_NATIVE !== '1' && !process.argv.includes('--list')) {
  throw new Error('Run browser workloads through verify-owner-native.sh in a normal native terminal.');
}

const port = Number(process.env.FRONTEND_FIXTURE_PORT ?? '4187');
const origin = 'https://127.0.0.1:' + port;
const evidenceLabel = process.env.FRONTEND_BROWSER_LABEL ?? 'browser';
export default defineConfig({
  testDir: './tests', testMatch: '**/*.browser.ts', fullyParallel: false, workers: 1, retries: 0, timeout: 40_000,
  expect: { timeout: 7_000 },
  use: {
    baseURL: origin, ignoreHTTPSErrors: true, locale:'en-GB', timezoneId:'UTC',
    viewport:{ width:1440,height:950 }, reducedMotion:'reduce',
    screenshot:'only-on-failure', trace:'retain-on-failure', video:'retain-on-failure',
  },
  reporter: [['list'],['junit',{outputFile:'evidence/' + evidenceLabel + '.xml'}],['html',{open:'never',outputFolder:'playwright-report/' + evidenceLabel}]],
  outputDir: 'test-results/' + evidenceLabel,
  snapshotPathTemplate: process.env.FRONTEND_VISUAL_CANDIDATES === '1'
    ? '{testDir}/../evidence/visual-candidates/{projectName}/{arg}{ext}'
    : '{testDir}/visual-baselines/{projectName}/{arg}{ext}',
  webServer: { command:'node tools/synthetic-server.mjs', url:origin+'/health/ready', ignoreHTTPSErrors:true, timeout:15_000, reuseExistingServer:false },
  projects: [
    { name:'chromium', use:{ browserName:'chromium' } },
    { name:'firefox', grep:/@critical/, use:{ browserName:'firefox' } },
    { name:'webkit', grep:/@critical/, use:{ browserName:'webkit' } },
    { name:'mobile', grep:/@responsive/, use:{ ...devices['iPhone 13'], browserName:'webkit' } },
  ],
});
