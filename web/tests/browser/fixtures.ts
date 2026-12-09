import { expect, test as base, type LaunchOptions } from "@playwright/test";
import { expectedMissingPageDiagnostic } from "../../scripts/browser-diagnostics.mjs";
import { withFirefoxLaunch } from "../../scripts/firefox-launch.mjs";

export { expect };
export const test = base.extend<
  { browserHealth: void },
  { launchOptions: LaunchOptions }
>({
  launchOptions: [
    async ({ browserName, launchOptions }, use) => {
      const mode = process.env.ORCHESTRIX_FIREFOX_LAUNCH_MODE;
      if (
        browserName === "firefox" &&
        (mode === "canonical-temp" || mode === "isolated-app-data")
      ) {
        await withFirefoxLaunch(mode, launchOptions, use);
      } else {
        await use(launchOptions);
      }
    },
    { scope: "worker" },
  ],
  browserHealth: [
    async ({ page, baseURL }, use) => {
      const origin = new URL(baseURL!).origin;
      const errors: string[] = [];
      const missingPage = new URL("missing-page/", baseURL).href;
      const consoleErrors: { text: string; url: string }[] = [];
      let receivedExpected404 = false;
      page.on("pageerror", (error) => errors.push(error.message));
      page.on("console", (message) => {
        if (message.type() === "error") {
          consoleErrors.push({
            text: message.text(),
            url: message.location().url,
          });
        }
      });
      page.on("request", (request) => {
        if (!request.url().startsWith(origin + "/"))
          errors.push(`Unexpected network request: ${request.url()}`);
      });
      page.on("requestfailed", (request) =>
        errors.push(
          `Failed request: ${request.url()} ${request.failure()?.errorText}`,
        ),
      );
      page.on("response", (response) => {
        if (response.status() < 400) return;
        if (
          response.status() === 404 &&
          response.url() === missingPage &&
          response.request().isNavigationRequest() &&
          response.frame() === page.mainFrame()
        ) {
          receivedExpected404 = true;
          return;
        }
        errors.push(`HTTP ${response.status()} ${response.url()}`);
      });
      await use();
      for (const diagnostic of consoleErrors) {
        if (
          !expectedMissingPageDiagnostic(
            diagnostic,
            missingPage,
            receivedExpected404,
          )
        ) {
          errors.push(diagnostic.text);
        }
      }
      expect(errors).toEqual([]);
    },
    { auto: true },
  ],
});
