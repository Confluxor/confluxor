import { defineConfig } from 'vitest/config';
export default defineConfig({
  test: {
    environment: 'jsdom', environmentOptions: { jsdom: { url: 'https://console.test/' } },
    include: ['tests/**/*.unit.{ts,tsx}'],
    reporters: ['default', 'junit'],
    outputFile: { junit: 'evidence/unit.xml' },
    coverage: {
      include: ['src/**/*.{ts,tsx}'], reporter: ['text', 'json-summary', 'html'],
      thresholds: { 'src/api.ts': { lines: 90, branches: 85 }, 'src/auth.ts': { lines: 90, branches: 85 } }
    },
  },
});
