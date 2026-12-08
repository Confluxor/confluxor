import { defineConfig } from 'vite';

const policy = "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'; object-src 'none'";
export default defineConfig({
  base: '/console/',
  appType: 'spa',
  build: { sourcemap: false },
  preview: { headers: { 'Content-Security-Policy': policy, 'Referrer-Policy': 'no-referrer', 'X-Content-Type-Options': 'nosniff' } },
});
