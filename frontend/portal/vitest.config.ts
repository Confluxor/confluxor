import { defineConfig } from 'vitest/config';

const criticalThreshold = { lines:90, branches:85 };
export default defineConfig({
  test: {
    environment: 'jsdom', environmentOptions: { jsdom: { url: 'https://console.test/' } },
    include: ['tests/**/*.unit.{ts,tsx}'],
    reporters: ['default', 'junit'],
    outputFile: { junit: 'evidence/unit.xml' },
    coverage: {
      include: ['src/**/*.{ts,tsx}'], reporter: ['text', 'json-summary', 'html'],
      thresholds: {
        'src/api.ts':criticalThreshold,
        'src/auth.ts':criticalThreshold,
        'src/routes.ts':criticalThreshold,
        'src/session.tsx':criticalThreshold,
        'src/app.tsx':criticalThreshold,
        'src/pages/workspace-directory.tsx':criticalThreshold,
        'src/pages/personal-setup.tsx':criticalThreshold,
        'src/pages/configuration-plan.tsx':criticalThreshold,
        'src/pages/configuration-lifecycle.tsx':criticalThreshold,
        'src/pages/engineering-generations.tsx':criticalThreshold,
        'src/pages/installation-finance.tsx':criticalThreshold,
        'src/pages/funding-ceiling.tsx':criticalThreshold,
        'src/pages/provider-models.tsx':criticalThreshold,
        'src/pages/credential-references.tsx':criticalThreshold,
        'src/pages/billing-reconciliation.ts':criticalThreshold,
        'src/pages/workspace-name.tsx':criticalThreshold,
        'src/pages/personal-cases.tsx':criticalThreshold,
        'src/pages/personal-governance.tsx':criticalThreshold,
        'src/pages/installation-governance.tsx':criticalThreshold,
        'src/pages/installation.tsx':criticalThreshold,
        'src/pages/workspace.tsx':criticalThreshold,
        'src/pages/workspace-operations.tsx':criticalThreshold,
        'src/pages/membership-admin.tsx':criticalThreshold,
        'src/pages/reports.tsx':criticalThreshold,
        'src/pages/engineer.tsx':criticalThreshold,
        'src/pages/platform.tsx':criticalThreshold,
        'src/pages/data.tsx':criticalThreshold,
        'src/page-boundary.tsx':criticalThreshold,
        'src/main.tsx':criticalThreshold,
        'src/pages/engineering-review.tsx':criticalThreshold,
        'src/pages/execution.tsx':criticalThreshold,
        'src/pages/settings.tsx':criticalThreshold,
        'src/pages/financial.tsx':criticalThreshold,
      }
    },
  },
});
