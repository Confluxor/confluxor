import AxeBuilder from "@axe-core/playwright";
import { expect, test } from "../browser/fixtures";
import { routes } from "../../src/content/routes.mjs";

const tags = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"];
for (const [path] of [...routes, ["missing-page/"]]) {
  test(`WCAG tagged checks for ${path || "/"}`, async ({ page }) => {
    await page.goto(path || "./");
    const analysis = await new AxeBuilder({ page }).withTags(tags).analyze();
    expect(analysis.violations).toEqual([]);
  });
}

test("dark mobile navigation and tabs pass automated accessibility checks", async ({
  page,
}) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto("installation/");
  await page
    .getByRole("combobox", { name: "Color theme" })
    .selectOption("dark");
  await page.getByRole("tab", { name: "Native packages" }).click();
  await page.getByText("Menu", { exact: true }).click();
  expect(
    (await new AxeBuilder({ page }).withTags(tags).analyze()).violations,
  ).toEqual([]);
});

test("skip link is first and moves keyboard focus to the main content", async ({
  page,
}) => {
  await page.goto("./");
  const skip = page.getByRole("link", { name: "Skip to content" });
  await page.keyboard.press("Tab");
  await expect(skip).toBeFocused();
  expect(
    await skip.evaluate((element) => getComputedStyle(element).outlineStyle),
  ).toBe("solid");
  await page.keyboard.press("Enter");
  await expect(page.getByRole("main")).toBeFocused();
  await page.keyboard.press("Tab");
  await expect(
    page.getByRole("link", { name: "Getting started", exact: true }),
  ).toBeFocused();
});
