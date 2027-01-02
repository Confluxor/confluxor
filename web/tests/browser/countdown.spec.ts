import { expect, test } from "./fixtures";
import launch from "../../src/config/launch.json" with { type: "json" };
const port = Number(process.env.ORCHESTRIX_PORT ?? 4175) + 1;
test.use({ baseURL: `http://127.0.0.1:${port}/` });
const target = launch.target ? Date.parse(launch.target) : null;

// The configured value also supplies the test clock, so the operator can reschedule in JSON.
test("timer follows wall time through second ticks and an idle-tab jump", async ({
  page,
}) => {
  if (target !== null) {
    await page.clock.install({ time: new Date(target - 120000) });
    await page.clock.pauseAt(new Date(target - 60000));
  }
  await page.goto("./");
  const timer = page.locator("[data-countdown]");
  if (target === null) {
    await expect(
      page.getByText("The target launch date awaits confirmation."),
    ).toBeVisible();
    return;
  }
  await expect(timer.locator("[data-unit]")).toHaveCount(4);
  await expect(timer.locator("[data-unit]")).toHaveText([
    "00",
    "00",
    "01",
    "00",
  ]);
  await page.clock.runFor(1000);
  await expect(timer.locator("[data-unit]")).toHaveText([
    "00",
    "00",
    "00",
    "59",
  ]);
  await page.clock.fastForward(58000);
  await page.evaluate(() => window.dispatchEvent(new Event("pageshow")));
  await expect(timer.locator("[data-unit]")).toHaveText([
    "00",
    "00",
    "00",
    "01",
  ]);
});

test("expiry retains availability and permanently stops at zero", async ({
  page,
}) => {
  if (target !== null)
    await page.clock.install({ time: new Date(target - 1000) });
  await page.goto("./");
  const downloads = page.getByRole("link", { name: /^Download/ });
  await expect(downloads).toHaveCount(0);
  if (target === null) {
    await expect(page.locator("[data-countdown]")).toHaveCount(0);
    return;
  }
  const mode = await page.locator("meta[name=robots]").getAttribute("content");
  await page.clock.fastForward(5000);
  await expect(
    page.getByText("Release is pending final approval."),
  ).toBeVisible();
  await expect(page.locator("[data-unit]")).toHaveText([
    "00",
    "00",
    "00",
    "00",
  ]);
  await page.clock.fastForward(86400000);
  await expect(downloads).toHaveCount(0);
  await expect(
    page.locator(
      "a[href*='github.com']:not([href='https://github.com/Confluxor/confluxor']), a[download], [data-copy]",
    ),
  ).toHaveCount(0);
  await expect(page.locator("[data-resource=downloads]")).toContainText(
    "Coming Soon",
  );
  await expect(page.locator("meta[name=robots]")).toHaveAttribute(
    "content",
    mode!,
  );
  await expect(page.locator("[data-unit]")).toHaveText([
    "00",
    "00",
    "00",
    "00",
  ]);
});

test("small-screen timer labels remain legible and updates can be hidden", async ({
  page,
}) => {
  await page.setViewportSize({ width: 320, height: 720 });
  await page.goto("./");
  if (target === null) {
    await expect(page.locator("#launch-heading")).toBeVisible();
    return;
  }
  const digits = page.locator("[data-digits]");
  await expect(digits).toHaveAttribute("aria-live", "off");
  await expect(digits.locator("dt")).toHaveText([
    "Days",
    "Hours",
    "Minutes",
    "Seconds",
  ]);
  const dimensions = await digits.boundingBox();
  expect(dimensions!.x + dimensions!.width).toBeLessThanOrEqual(320);
  await page.getByRole("button", { name: "Hide timer" }).click();
  await expect(digits).toBeHidden();
  await expect(page.locator(".launch-panel time")).toBeVisible();
  await page.getByRole("button", { name: "Show timer" }).click();
  await expect(digits).toBeVisible();
});

test("static target is available without JavaScript in a distant visitor timezone", async ({
  browser,
  baseURL,
}) => {
  const context = await browser.newContext({
    baseURL,
    javaScriptEnabled: false,
    timezoneId: "Pacific/Auckland",
  });
  try {
    const page = await context.newPage();
    await page.goto("./");
    const panel = page.locator(".launch-panel");
    await expect(panel.getByRole("heading")).toHaveText("V1.0 target launch");
    await expect(panel.locator("[data-digits]")).toBeHidden();
    if (target !== null) {
      const date = new Intl.DateTimeFormat("en-GB", {
        timeZone: launch.timeZone,
        dateStyle: "full",
      }).format(target);
      await expect(panel.locator("time")).toHaveAttribute(
        "datetime",
        launch.target!,
      );
      await expect(panel.locator("time")).toContainText(date);
    } else {
      await expect(panel).toContainText("awaits confirmation");
    }
  } finally {
    await context.close();
  }
});
