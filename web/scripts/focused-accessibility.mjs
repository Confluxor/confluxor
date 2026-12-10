import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { once } from "node:events";
import { writeFile } from "node:fs/promises";
import { createInterface } from "node:readline";
import AxeBuilder from "@axe-core/playwright";
import { chromium } from "@playwright/test";

const output = process.argv[2];
assert.ok(output, "Supply the private browser receipt path");
assert.equal(process.env.ORCHESTRIX_PUBLICATION, "public-prelaunch");
const server = spawn(process.execPath, ["scripts/serve.mjs"], {
  env: { ...process.env, ORCHESTRIX_PORT: "0", ORCHESTRIX_SERVE_DIR: "dist" },
  stdio: ["ignore", "pipe", "inherit"],
});
const exited = once(server, "exit");
const lines = createInterface({ input: server.stdout });
let browser;
try {
  const [line] = await Promise.race([
    once(lines, "line"),
    exited.then(() => {
      throw new Error("The public build server exited before starting");
    }),
  ]);
  const address = /^Static website at (http:\/\/127\.0\.0\.1:\d+)\/$/.exec(
    line,
  );
  assert.ok(address, "The public build server must listen on loopback");
  browser = await chromium.launch();
  const cases = [];
  for (const [mode, width, height, theme] of [
    ["desktop-light", 1440, 900, "light"],
    ["mobile-dark", 390, 844, "dark"],
  ]) {
    const context = await browser.newContext({
      viewport: { width, height },
      isMobile: mode === "mobile-dark",
      hasTouch: mode === "mobile-dark",
      colorScheme: theme,
      reducedMotion: "reduce",
    });
    await context.route("**/*", (route) =>
      new URL(route.request().url()).origin === address[1]
        ? route.continue()
        : route.abort(),
    );
    try {
      for (const path of ["/", "/features/", "/roadmap/"]) {
        const page = await context.newPage();
        const response = await page.goto(address[1] + path);
        assert.equal(response?.status(), 200);
        await page
          .getByRole("combobox", { name: "Color theme" })
          .selectOption(theme);
        assert.equal(
          await page.locator("html").getAttribute("data-theme"),
          theme,
        );
        assert.ok(await page.getByRole("main").isVisible());
        const layout = await page.evaluate(async (scheme) => {
          const images = Array.from(document.images);
          for (const image of images) image.loading = "eager";
          await Promise.all(images.map((image) => image.decode()));
          await document.fonts.ready;
          return {
            width: innerWidth,
            height: innerHeight,
            scheme: matchMedia(`(prefers-color-scheme: ${scheme})`).matches,
            overflow: document.documentElement.scrollWidth > innerWidth,
          };
        }, theme);
        assert.deepEqual(layout, {
          width,
          height,
          scheme: true,
          overflow: false,
        });
        if (path === "/roadmap/") {
          for (const stage of ["v1", "v2", "v3"]) {
            const link = page.getByRole("link", {
              name: `Open the full-resolution ${stage.toUpperCase()} roadmap`,
            });
            const target = await link.getAttribute("href");
            assert.match(
              target,
              new RegExp(
                `^/assets/[a-f0-9]{64}/diagrams/roadmap-${stage}\\.png$`,
              ),
            );
            assert.equal(
              await page.locator(`section#${stage} img`).getAttribute("src"),
              target,
            );
            const image = await context.request.get(address[1] + target);
            assert.equal(image.status(), 200);
            assert.match(image.headers()["content-type"], /^image\/png\b/);
          }
        }
        const analysis = await new AxeBuilder({ page })
          .withTags(["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"])
          .analyze();
        assert.deepEqual(analysis.violations, [], `${mode} ${path}`);
        cases.push({
          path,
          mode,
          viewport: [width, height],
          theme,
          violations: 0,
        });
        await page.close();
        console.log(`Chromium ${mode} ${path}: zero accessibility violations`);
      }
    } finally {
      await context.close();
    }
  }
  await writeFile(
    output,
    JSON.stringify({ engine: "chromium", version: browser.version(), cases }),
  );
} finally {
  await browser?.close();
  lines.close();
  server.kill();
  await exited;
}
