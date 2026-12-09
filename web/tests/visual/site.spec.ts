import { expect, test } from "../browser/fixtures";

const cases = [
  ["home-light", "./", 1440, 900, "light"],
  ["home-mobile", "./", 390, 844, "light"],
  ["home-dark", "./", 1440, 900, "dark"],
  ["architecture", "architecture/", 1440, 900, "light"],
  ["features", "features/", 1440, 900, "light"],
  ["installation", "installation/", 1440, 900, "light"],
  ["installation-mobile-dark", "installation/", 390, 844, "dark"],
  ["docs-navigation", "docs/", 1440, 900, "light"],
  ["portal", "portal/", 1440, 900, "light"],
  ["release-preview", "releases/", 1440, 900, "light"],
  ["not-found", "missing-page/", 1440, 900, "light"],
] as const;
for (const state of ["private-preview", "public-prelaunch"]) {
  test.describe(state, () => {
    if (state === "public-prelaunch") {
      test.use({
        baseURL: `http://127.0.0.1:${Number(process.env.ORCHESTRIX_PORT ?? 4175) + 1}/`,
      });
    }
    for (const [name, path, width, height, colorScheme] of cases) {
      test(name, async ({ page }) => {
        await page.clock.setFixedTime(new Date("2026-12-09T12:00:00Z"));
        await page.setViewportSize({ width, height });
        await page.emulateMedia({ colorScheme });
        await page.goto(path);
        await page.evaluate(async () => {
          await document.fonts.ready;
          await Promise.all(
            Array.from(document.images, async (image) => {
              image.loading = "eager";
              await image.decode();
            }),
          );
        });
        await expect(page).toHaveScreenshot(`${state}-${name}.png`, {
          animations: "disabled",
          fullPage: true,
          maxDiffPixels: 120,
        });
      });
    }
  });
}
