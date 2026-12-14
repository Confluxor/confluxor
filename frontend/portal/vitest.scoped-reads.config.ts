import { defineConfig } from 'vitest/config';

export default defineConfig({
  test: {
    environment: 'jsdom',
    include: ['tests/v09-scoped-read-boundaries.retrospective.ts'],
    reporters: ['default'],
  },
});
