import { expect, test } from "./fixtures";
import { routes } from "../../src/content/routes.mjs";

for (const [path, title] of routes) {
  test(`route ${path || "/"} renders from static output`, async ({ page }) => {
    const response = await page.goto(path || "./");
    expect(response?.status()).toBe(200);
    expect(response?.headers()["content-security-policy"]).toContain(
      "connect-src 'none'",
    );
    await expect(page).toHaveTitle(`${title} | Confluxor`);
    await expect(
      page.getByRole("main").getByRole("heading", { level: 1 }),
    ).toBeVisible();
    await expect(page.locator('meta[name="robots"]')).toHaveAttribute(
      "content",
      /noindex/,
    );
    if (path)
      await expect(page.getByRole("heading", { level: 1 })).toHaveText(title);
  });
}

test("landing, getting started and documentation flow", async ({ page }) => {
  await page.goto("./");
  await expect(
    page.getByRole("link", { name: "Public source on GitHub" }).first(),
  ).toHaveAttribute("href", "https://github.com/Confluxor/confluxor");
  await page
    .getByRole("link", { name: "Getting started", exact: true })
    .click();
  await page
    .getByRole("link", { name: "Installation and availability" })
    .click();
  await expect(
    page.getByRole("heading", { name: "Installation", exact: true }),
  ).toBeVisible();
  await page
    .getByRole("navigation", { name: "Documentation", exact: true })
    .getByRole("link", { name: "CLI", exact: true })
    .click();
  await expect(
    page.getByRole("heading", { name: "CLI", exact: true }),
  ).toBeVisible();
  await page
    .getByRole("navigation", { name: "Primary", exact: true })
    .getByRole("link", { name: "Releases" })
    .click();
  await expect(
    page.getByText("Private preview", { exact: true }).first(),
  ).toBeVisible();
  await expect(page.getByRole("link", { name: /^Download/ })).toHaveCount(0);
});

test("install tabs support keyboard and disabled distribution stays unavailable", async ({
  page,
}) => {
  await page.goto("installation/");
  const source = page.getByRole("tab", { name: "Source checkout" });
  await expect(source).toHaveAttribute("aria-selected", "true");
  await source.focus();
  await page.keyboard.press("ArrowRight");
  const native = page.getByRole("tab", { name: "Native packages" });
  await expect(native).toBeFocused();
  await expect(native).toHaveAttribute("aria-selected", "true");
  await expect(page.getByRole("tabpanel")).toContainText(
    "Unavailable in this publication state",
  );
  await page.keyboard.press("End");
  await expect(page.getByRole("tab", { name: "Containers" })).toBeFocused();
  await page.keyboard.press("ArrowRight");
  await expect(source).toBeFocused();
  await expect(page.getByRole("tabpanel")).toContainText(
    "scripts/check-portable.py",
  );
  await page.getByRole("tab", { name: "Release archives" }).click();
  await expect(page.getByRole("tabpanel")).toContainText(
    "Unavailable in this publication state",
  );
  await expect(page.getByRole("link", { name: /^Download/ })).toHaveCount(0);
});

test("code copy supplies the exact command and live status without touching the system clipboard", async ({
  page,
}) => {
  await page.addInitScript(() => {
    Object.defineProperty(navigator, "clipboard", {
      value: {
        async writeText(value: string) {
          document.documentElement.dataset.copied = value;
        },
      },
    });
  });
  await page.goto("installation/");
  const command = "python3 -I -B scripts/check-portable.py check";
  const copy = page.getByRole("button", {
    name: "Copy code for Validate a source checkout",
  });
  await copy.focus();
  await page.keyboard.press("Enter");
  await expect(page.locator("html")).toHaveAttribute("data-copied", command);
  await expect(page.getByRole("status").first()).toHaveText(
    "Copied to clipboard.",
  );
});

test("clipboard refusal selects code for manual copy", async ({ page }) => {
  await page.addInitScript(() => {
    Object.defineProperty(navigator, "clipboard", {
      value: {
        async writeText() {
          throw new Error("Clipboard denied");
        },
      },
    });
  });
  await page.goto("installation/");
  await page
    .getByRole("button", { name: "Copy code for Validate a source checkout" })
    .click();
  await expect(page.getByRole("status").first()).toHaveText(
    "Use your keyboard or browser menu to copy the code.",
  );
  expect(await page.evaluate(() => window.getSelection()?.toString())).toBe(
    "python3 -I -B scripts/check-portable.py check",
  );
});

test("mobile navigation opens, closes with Escape, and reaches the portal", async ({
  page,
  browserName,
}) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto("./");
  const menu = page.getByText("Menu", { exact: true });
  await menu.focus();
  await page.keyboard.press("Enter");
  const nav = page.getByRole("navigation", { name: "Mobile primary" });
  await expect(nav).toBeVisible();
  // macOS WebKit uses Option+Tab to include links in sequential focus.
  const tab =
    browserName === "webkit" && process.platform === "darwin"
      ? "Alt+Tab"
      : "Tab";
  const features = nav.getByRole("link", { name: "Features" });
  await page.keyboard.press(tab);
  await expect(features).toBeFocused();
  await page.keyboard.press("Escape");
  await expect(nav).toBeHidden();
  await expect(menu).toBeFocused();
  await page.keyboard.press("Enter");
  await expect(nav).toBeVisible();
  for (const name of ["Features", "Architecture", "Portal"]) {
    await page.keyboard.press(tab);
    await expect(nav.getByRole("link", { name, exact: true })).toBeFocused();
  }
  await page.keyboard.press("Enter");
  await expect(page.getByRole("heading", { level: 1 })).toHaveText("Portal");
  await page.getByText("Documentation navigation", { exact: true }).click();
  await expect(
    page.getByRole("navigation", { name: "Documentation", exact: true }),
  ).toBeVisible();
});

test("theme selection persists through navigation and can follow system preference", async ({
  page,
}) => {
  await page.goto("./");
  const theme = page.getByRole("combobox", { name: "Color theme" });
  await theme.selectOption("dark");
  await expect(page.locator("html")).toHaveCSS("color-scheme", "dark");
  await page.getByRole("link", { name: "View architecture" }).click();
  await expect(theme).toHaveValue("dark");
  await theme.selectOption("light");
  await expect(page.locator("html")).toHaveCSS("color-scheme", "light");
  await page.emulateMedia({ colorScheme: "dark" });
  await theme.selectOption("system");
  await expect(page.locator("html")).toHaveCSS("color-scheme", "dark");
});

test("portal shows both design previews and distinguishes production availability", async ({
  page,
}) => {
  await page.goto("portal/");
  await expect(
    page.getByRole("heading", { name: "Admin", exact: true }),
  ).toBeVisible();
  await expect(
    page.getByRole("heading", { name: "User", exact: true }),
  ).toBeVisible();
  await expect(page.locator('[data-resource="screenshots"]')).toContainText(
    "Coming Soon",
  );
  const previews = page.locator("main figure");
  await expect(previews).toHaveCount(2);
  for (const preview of await previews.all()) {
    await expect(preview.locator("figcaption")).toContainText(
      "Design preview with synthetic data",
    );
    const image = preview.getByRole("img");
    await expect(image).toHaveAttribute("width", "1920");
    await expect(image).toHaveAttribute("height", "1080");
    const link = preview.getByRole("link", { name: /Open full-size/ });
    await expect(link).toHaveAttribute(
      "href",
      /portal-(?:admin|user)[\w.-]*\.png$/,
    );
  }
});

test("not-found response is a 404 and offers accessible recovery", async ({
  page,
}) => {
  expect((await page.goto("missing-page/"))?.status()).toBe(404);
  await expect(page.getByRole("heading", { level: 1 })).toHaveText(
    "Page not found",
  );
  await expect(page.locator('link[rel="canonical"]')).toHaveCount(0);
  await page.getByRole("link", { name: "Browse documentation" }).click();
  await expect(page.getByRole("heading", { level: 1 })).toHaveText(
    "Documentation",
  );
});

test("layout reflows at 320 CSS pixels across the site", async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 750 });
  for (const [path] of routes) {
    await page.goto(path || "./");
    if (path === "portal/") {
      await page.locator("main figure img").evaluateAll(async (images) => {
        await Promise.all(
          images.map(async (element) => {
            const image = element as HTMLImageElement;
            image.loading = "eager";
            await image.decode();
          }),
        );
      });
    }
    expect(
      await page.evaluate(() => document.documentElement.scrollWidth),
      path,
    ).toBeLessThanOrEqual(320);
  }
});

test("navigation and installation remain available when JavaScript is disabled", async ({
  browser,
  baseURL,
}) => {
  const context = await browser.newContext({
    javaScriptEnabled: false,
    baseURL,
    viewport: { width: 390, height: 844 },
  });
  try {
    const page = await context.newPage();
    await page.goto("installation/");
    await expect(
      page.getByRole("heading", { name: "Developer source workflow" }),
    ).toBeVisible();
    await expect(
      page.getByRole("heading", { name: "Native installation" }),
    ).toBeVisible();
    await expect(
      page.getByRole("heading", { name: "Container distribution" }),
    ).toBeVisible();
    await page.getByText("Menu", { exact: true }).click();
    await expect(
      page.getByRole("navigation", { name: "Mobile primary" }),
    ).toBeVisible();
  } finally {
    await context.close();
  }
});

test("local rendering stays within a 600 ms main-thread and DOM setup budget", async ({
  page,
  browserName,
}, info) => {
  const measurements = [];
  for (const path of ["./", "architecture/", "installation/"]) {
    await page.goto(path);
    const timing = await page.evaluate(() => {
      const nav = performance.getEntriesByType(
        "navigation",
      )[0] as PerformanceNavigationTiming;
      return {
        domAfterResponseMs: Math.max(
          0,
          nav.domContentLoadedEventEnd - nav.responseEnd,
        ),
        paint: performance
          .getEntriesByType("paint")
          .map(({ name, startTime }) => ({ name, startTime })),
      };
    });
    expect(timing.domAfterResponseMs).toBeLessThan(600);
    measurements.push({ path, browserName, ...timing });
  }
  await info.attach("render-timing", {
    body: JSON.stringify(measurements, null, 2),
    contentType: "application/json",
  });
});
