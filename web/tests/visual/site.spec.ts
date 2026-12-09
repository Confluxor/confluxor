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
for (const [name, path, width, height, colorScheme] of cases) {
  test(name, async ({ page }) => {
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
    await expect(page).toHaveScreenshot(`${name}.png`, {
      animations: "disabled",
      fullPage: true,
      maxDiffPixels: 120,
    });
  });
}
