import { readFileSync } from 'node:fs';
import { chromium } from 'playwright';
import { expect } from '@playwright/test';
import assert from 'node:assert/strict';

const { origin, workspace, task, spki } = JSON.parse(readFileSync(0,'utf8'));
const browser = await chromium.launch({ args:['--ignore-certificate-errors-spki-list=' + spki], timeout:15_000 });
try {
  const page = await browser.newPage();
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  const base = origin + '/console/engineer/' + workspace;
  const runs = {};
  for (const [mode,answer] of [['Analyze','regression'],['Assist','diagnosis'],['Build','reproduction']]) {
    await page.goto(base + '/tasks/' + task);
    const popup = page.waitForEvent('popup');
    await page.getByRole('button',{ name:'Sign in',exact:true }).click();
    await popup;
    await page.getByLabel('Execution mode').selectOption(mode);
    await page.getByRole('button',{name:'Start '+mode,exact:true}).click();
    await page.getByRole('dialog').getByRole('button',{name:'Confirm',exact:true}).click();
    await page.getByRole('heading',{name:mode+' run',exact:true}).waitFor();
    const run = new URL(page.url()).pathname.split('/').at(-1);
    await page.getByRole('link',{name:'Open clarifications',exact:true}).click();
    await page.getByRole('row').filter({hasText:run}).getByRole('button',{name:'Review questions',exact:true}).click();
    const scoped = page.getByRole('region',{name:'Answer scoped clarification',exact:true});
    const fields = await scoped.getByRole('textbox').all();
    assert.ok(fields.length > 0);
    for (const field of fields) await field.fill(answer);
    await scoped.getByRole('button',{name:'Submit scoped answers'}).press('Enter');
    await scoped.getByText('Clarification response recorded.',{exact:false}).waitFor();
    await scoped.getByRole('link',{name:'Open run',exact:true}).click();
    const execution = page.getByRole('region',{name:'Current execution',exact:true});
    await expect.poll(async () => {
      await execution.getByRole('button',{name:'Refresh status',exact:true}).click();
      const status = execution.locator('dt').getByText('State',{exact:true}).locator('..').locator('dd');
      return status.textContent();
    }, { timeout:25_000 }).toBe('Completed');
    if (mode !== 'Build') {
      await page.getByRole('button',{name:'Engineering output',exact:true}).click();
      await page.getByRole('region',{name:'Engineering output',exact:true}).getByRole('term').first().waitFor({timeout:15_000});
    }
    runs[mode] = run;
  }
  assert.deepEqual(errors,[]);
  process.stdout.write(JSON.stringify({ runs }));
} finally { await browser.close(); }
