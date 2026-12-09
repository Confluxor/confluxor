import { expect, test as base } from "@playwright/test";

export { expect };
export const test = base.extend<{ browserHealth: void }>({
  browserHealth: [
    async ({ page, baseURL }, use) => {
      const origin = new URL(baseURL!).origin;
      const errors: string[] = [];
      page.on("pageerror", (error) => errors.push(error.message));
      page.on("console", (message) => {
        if (
          message.type() === "error" &&
          !/\b404\b|status of 404|404 \(Not Found\)/i.test(message.text())
        )
          errors.push(message.text());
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
        if (
          response.status() >= 400 &&
          !(
            response.status() === 404 &&
            response.url().endsWith("/missing-page/")
          )
        )
          errors.push(`HTTP ${response.status()} ${response.url()}`);
      });
      await use();
      expect(errors).toEqual([]);
    },
    { auto: true },
  ],
});
