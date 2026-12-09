import { chromium, firefox, webkit } from "@playwright/test";

for (const engine of [chromium, firefox, webkit]) {
  try {
    const browser = await engine.launch({ timeout: 10_000 });
    console.log(`${engine.name()} ${browser.version()} started`);
    await browser.close();
  } catch (error) {
    console.error(`${engine.name()}: ${error.message}`);
    process.exitCode = 1;
  }
}
