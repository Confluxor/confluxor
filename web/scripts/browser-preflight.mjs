import { mkdirSync, writeFileSync } from "node:fs";
import { chromium, firefox, webkit } from "@playwright/test";

const engines = [];
for (const engine of [chromium, firefox, webkit]) {
  try {
    const browser = await engine.launch({ timeout: 10_000 });
    console.log(`${engine.name()} ${browser.version()} started`);
    await browser.close();
    engines.push({ name: engine.name(), available: true });
  } catch (error) {
    console.error(`${engine.name()}: ${error.message}`);
    engines.push({ name: engine.name(), available: false });
  }
}

mkdirSync(".reports", { recursive: true });
writeFileSync(
  ".reports/browser-preflight.json",
  JSON.stringify(engines, null, 2) + "\n",
);
