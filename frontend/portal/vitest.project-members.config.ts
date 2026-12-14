import { defineConfig } from 'vitest/config';

export default defineConfig({
  test: {
    environment: 'jsdom',
    environmentOptions: { jsdom: { url: 'https://console.test/' } },
    include: ['tests/v09-project-members.retrospective.tsx'],
    reporters: ['default'],
  },
});
