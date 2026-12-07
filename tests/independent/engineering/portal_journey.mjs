// The issuer is synthetic. All portal assets, callbacks and API routes use the installed worker.
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { readFileSync } from 'node:fs';
import { createHash, randomUUID } from 'node:crypto';
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE || 'playwright');
const { origin, issuer, workspace, run, token, spki } = JSON.parse(readFileSync(0, 'utf8'));
assert.equal(new URL(origin).hostname, '127.0.0.1');
assert.equal(new URL(issuer).hostname, 'issuer.fixture.invalid');
const browser = await chromium.launch({args: ['--ignore-certificate-errors-spki-list=' + spki]});
try {
  const context = await browser.newContext({serviceWorkers: 'block'});
  const code = randomUUID();
  let challenge;
  await context.route('**/*', async route => {
    const request = route.request();
    const url = new URL(request.url());
    if (url.origin === origin) return route.continue();
    if (url.origin !== new URL(issuer).origin) return route.abort();
    const headers = {'Access-Control-Allow-Origin': origin};
    if (url.pathname === '/discovery') return route.fulfill({headers, json: {
      issuer, authorization_endpoint: issuer + 'authorize', token_endpoint: issuer + 'token',
      code_challenge_methods_supported: ['S256']
    }});
    if (url.pathname === '/authorize') {
      assert.equal(url.searchParams.get('code_challenge_method'), 'S256');
      challenge = url.searchParams.get('code_challenge');
      const callback = new URL('/team/callback', origin);
      callback.search = new URLSearchParams({state: url.searchParams.get('state'), code});
      return route.fulfill({contentType: 'text/html', body: '<script>location.replace(' + JSON.stringify(callback.href) + ')</script>'});
    }
    if (url.pathname === '/token') {
      const form = new URLSearchParams(request.postData());
      assert.equal(form.get('code'), code);
      assert.equal(createHash('sha256').update(form.get('code_verifier')).digest('base64url'), challenge);
      return route.fulfill({headers, json: {access_token: token, token_type: 'Bearer'}});
    }
    return route.abort();
  });
  const page = await context.newPage();
  await page.goto(origin + '/team');
  const activate = async locator => { await locator.focus(); await page.keyboard.press('Enter'); };
  await activate(page.locator('#login'));
  await page.getByRole('status').filter({hasText:'Signed in. Select your workspace.'}).waitFor();
  await page.locator('#workspace').fill(workspace);
  await activate(page.locator('#select-workspace'));
  await page.getByRole('heading', {name:'Current membership',exact:true}).waitFor();
  await activate(page.locator('#questions'));
  await activate(page.getByRole('button', {name:'Answer questions for run ' + run,exact:true}));
  await page.locator('#question-fields textarea[data-key="acceptance"]').focus();
  await page.keyboard.type('reproduction');
  await activate(page.locator('#answer'));
  await page.getByRole('heading', {name:'Scoped answer result',exact:true}).waitFor();
  // Wait for the same server-side run to finish before requesting a review.
  for (let attempt = 0; attempt < 80; attempt++) {
    await activate(page.locator('#run-show'));
    if ((await page.locator('#results').innerText()).includes('Completed')) break;
    await new Promise(resolve => setTimeout(resolve,250));
  }
  await activate(page.locator('#review'));
  await page.getByRole('heading', {name:'Exact publication manifest',exact:true}).waitFor();
  const digest = await page.locator('#digest').inputValue();
  assert.match(digest,/^[0-9a-f]{64}$/i);
  await page.locator('#approval').focus();
  await page.keyboard.press('Space');
  await activate(page.locator('#approve'));
  await page.getByRole('status').filter({hasText:'Exact manifest approved.'}).waitFor();
  await activate(page.locator('#logout'));
  assert.equal(await page.locator('#workspace').inputValue(),'');
  assert.equal(await page.locator('#digest').inputValue(),'');
  process.stdout.write(digest);
} finally { await browser.close(); }
