import { defineConfig } from "astro/config";
import { publication } from "./src/config/publication.mjs";

export default defineConfig({
  output: "static",
  base: publication.base,
  ...(publication.site ? { site: publication.site } : {}),
  trailingSlash: "always",
  build: { format: "directory", inlineStylesheets: "never" },
  server: { host: "127.0.0.1" },
  devToolbar: { enabled: false },
  vite: { build: { assetsInlineLimit: 0 } },
});
