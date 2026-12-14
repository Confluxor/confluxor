import { defineConfig } from 'vitest/config';

export default defineConfig({
  test: {
    environment: 'jsdom',
    environmentOptions: { jsdom: { url: 'https://console.test/' } },
    include: ['tests/v07-exception-history-custody.retrospective.tsx'],
    reporters: ['default'],
  },
});
