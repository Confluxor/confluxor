import { defineConfig } from 'vitest/config';

export default defineConfig({
  test: {
    environment: 'jsdom',
    environmentOptions: { jsdom: { url: 'https://console.test/' } },
    include: ['tests/v061-wire-validation.retrospective.ts'],
    reporters: ['default'],
  },
});
