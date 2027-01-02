import AxeBuilder from "@axe-core/playwright";
import { expect, test } from "./fixtures";
import { routes } from "../../src/content/routes.mjs";

const port = Number(process.env.ORCHESTRIX_PORT ?? 4175) + 1;
test.use({ baseURL: `http://127.0.0.1:${port}/` });

test("public guides have canonical metadata and no private actions", async ({
  page,
}) => {
  for (const [path] of routes) {
    const response = await page.goto(path || "./");
    expect(response?.status()).toBe(200);
    expect(response?.headers()["x-robots-tag"]).toBeUndefined();
    await expect(page.locator('link[rel="canonical"]')).toHaveAttribute(
      "href",
      "https://confluxor.io/" + path,
    );
    await expect(page.locator('meta[name="robots"]')).toHaveAttribute(
      "content",
      "index,follow",
    );
    await expect(
      page.locator(
        'a[href*="github.com"]:not([href="https://github.com/Confluxor/confluxor"]), a[download]',
      ),
    ).toHaveCount(0);
    await expect(
      page.locator('footer a[href="https://github.com/Confluxor/confluxor"]'),
    ).toBeVisible();
    if (path === "installation/") {
      await expect(
        page
          .locator("#local code")
          .filter({ hasText: "python3 -I -B scripts/check-portable.py check" }),
      ).toHaveCount(2);
      await expect(page.locator("#cloud")).toContainText("Coming soon");
    } else await expect(page.locator("[data-copy]")).toHaveCount(0);
  }
});

test("public mobile installation status remains readable without activatable placeholders", async ({
  page,
}) => {
  await page.setViewportSize({ width: 320, height: 700 });
  await page.goto("installation/");
  const availability = page.getByRole("list", { name: "Public availability" });
  await expect(availability.getByText("Coming Soon")).toHaveCount(5);
  await expect(availability.locator("a,button,[tabindex]")).toHaveCount(0);
  expect(
    await page.evaluate(() => document.documentElement.scrollWidth),
  ).toBeLessThanOrEqual(320);
  await expect(
    page.getByRole("link", { name: "Product availability" }),
  ).toBeVisible();
});

test("public landing page passes WCAG checks with the countdown running", async ({
  page,
}) => {
  await page.goto("./");
  expect(
    (
      await new AxeBuilder({ page })
        .withTags(["wcag2a", "wcag2aa", "wcag21aa", "wcag22aa"])
        .analyze()
    ).violations,
  ).toEqual([]);
});
