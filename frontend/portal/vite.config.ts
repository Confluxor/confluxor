import { defineConfig } from 'vite';

const policy = "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'; object-src 'none'";
export default defineConfig({
  base: '/console/',
  appType: 'spa',
  // The shell links its stylesheet directly. Authenticated panels use native dynamic import.
  build: { sourcemap: false, modulePreload: false },
  preview: { headers: { 'Content-Security-Policy': policy, 'Referrer-Policy': 'no-referrer', 'X-Content-Type-Options': 'nosniff' } },
});
