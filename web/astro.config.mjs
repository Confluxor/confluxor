import { defineConfig } from "astro/config";
import { fingerprintOutput } from "./scripts/fingerprint.mjs";
import { publication } from "./src/config/publication.mjs";

export default defineConfig({
  output: "static",
  integrations:
    publication.mode === "public-prelaunch"
      ? [
          {
            name: "prelaunch-asset-identity",
            hooks: {
              "astro:build:done": ({ dir }) =>
                fingerprintOutput(dir, publication.site),
            },
          },
        ]
      : [],
  base: publication.base,
  ...(publication.site ? { site: publication.site } : {}),
  trailingSlash: "always",
  build: { format: "directory", inlineStylesheets: "never" },
  server: { host: "127.0.0.1" },
  devToolbar: { enabled: false },
  vite: { build: { assetsInlineLimit: 0 } },
});
