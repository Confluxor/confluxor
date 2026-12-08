import { chromium, firefox, webkit } from 'playwright';
import { writeFileSync } from 'node:fs';
const selected = process.argv.slice(2);
const results = [];
for (const type of [chromium, firefox, webkit]) {
  if (selected.length && !selected.includes(type.name())) continue;
  let browser;
  try {
    browser = await type.launch({ timeout:12_000 });
    const page = await browser.newPage();
    await page.setContent('<main>Browser prerequisite</main>');
    if (await page.locator('main').textContent() !== 'Browser prerequisite') throw new Error('Browser did not render fixture.');
    results.push({ browser:type.name(), status:'available', version:browser.version() });
  } catch (error) {
    const messages = String(error).split('\n');
    const category = messages.find(line => /permission denied|operation not permitted|sandbox|MachPort/i.test(line) && !line.includes('launching'));
    results.push({ browser:type.name(), status:'blocked', diagnostic:(category ?? messages[0]).replace(/\x1b\[[0-9;]*m/g,'').trim().slice(0,350) });
  } finally { await browser?.close(); }
}
writeFileSync('evidence/browser-prerequisites.json',JSON.stringify(results,null,2)+'\n');
if (results.some(result => result.status === 'blocked') || !results.length) process.exitCode = 1;
