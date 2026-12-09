import { writeFileSync } from 'node:fs';
import { chromium, firefox, webkit } from 'playwright';

if (process.env.ORCHESTRIX_V061_OWNER_NATIVE !== '1') {
  console.error('Start browser verification through verify-owner-native.sh in a normal terminal.');
  process.exit(2);
}

const engines = [chromium, firefox, webkit];
const results = [];
let failedEngine;
let browser;
const save = () => writeFileSync('evidence/browser-prerequisites.json', JSON.stringify(results, null, 2) + '\n');
const interrupt = async () => {
  await browser?.close().catch(() => undefined);
  process.exit(130);
};
process.once('SIGINT', interrupt);
process.once('SIGTERM', interrupt);

for (const engine of engines) {
  if (failedEngine) {
    results.push({ browser: engine.name(), status: 'blocked', diagnostic: 'Startup halted after ' + failedEngine + ' failed.' });
    continue;
  }
  try {
    browser = await engine.launch({ timeout: 12_000 });
    const page = await browser.newPage();
    await page.setContent('<main>Browser prerequisite</main>');
    if (await page.locator('main').textContent() !== 'Browser prerequisite') throw new Error('Browser did not render the prerequisite page.');
    results.push({ browser: engine.name(), status: 'available', version: browser.version() });
  } catch (error) {
    failedEngine = engine.name();
    const messages = String(error).split('\n');
    const category = messages.find(line => /permission denied|operation not permitted|sandbox|MachPort/i.test(line) && !line.includes('launching'));
    results.push({ browser: failedEngine, status: 'blocked', diagnostic: (category ?? messages[0]).replace(/\x1b\[[0-9;]*m/g, '').trim().slice(0, 350) });
  } finally {
    // Persist partial evidence before cleanup in case the process itself crashes.
    save();
    try {
      await browser?.close();
    } catch {
      failedEngine = engine.name();
      results[results.length - 1] = { browser: failedEngine, status: 'blocked', diagnostic: 'Browser prerequisite cleanup failed.' };
    }
    browser = undefined;
  }
}
save();
if (failedEngine) process.exitCode = 1;
