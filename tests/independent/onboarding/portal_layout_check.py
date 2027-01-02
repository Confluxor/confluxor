#!/usr/bin/env python3
"""Spacing and width rules of the portal stylesheet, measured in a real browser on the markup the pages use."""
import pathlib
import subprocess
import unittest

PORTAL = pathlib.Path(__file__).resolve().parents[3] / "frontend/portal"

SCRIPT = r'''
import { chromium } from 'playwright';
import { readFileSync } from 'node:fs';
const css = readFileSync('src/style.css', 'utf8');
const body = `<main>
<div class="panel" id="panel"><div class="flow">
<fieldset class="stack form" id="form"><legend>Intent</legend><label>Prompt<textarea></textarea></label></fieldset>
<dialog id="dialog">Sure?</dialog>
<dl class="facts" id="facts"><div><dt>State</dt><dd>x</dd></div></dl>
<div class="flow" id="stage"><h3>Candidate</h3><div class="grid diff"><div class="addition" id="side"><h4 id="side-title">After</h4><pre>x</pre></div></div></div>
</div></div>
<div class="actions pair" id="buttons"><button>One</button></div>
<section class="panel" id="after">History</section></main>`;
const browser = await chromium.launch();
const page = await browser.newPage({ viewport: { width: 1280, height: 900 } });
await page.setContent(`<style>${css}</style>${body}`);
const out = await page.evaluate(() => {
  document.getElementById('dialog').showModal();
  const at = document.getElementById('dialog').getBoundingClientRect();
  const off = Math.abs(at.left + at.width / 2 - 640) + Math.abs(at.top + at.height / 2 - 450);
  document.getElementById('dialog').close();
  const box = id => document.getElementById(id).getBoundingClientRect();
  const inner = box('panel').width - 2 * 19;
  const failures = [];
  const expect = (ok, what) => { if (!ok) failures.push(what); };
  expect(off < 4, `dialog is ${off} off centre`);
  expect(getComputedStyle(document.getElementById('form')).borderTopWidth === '0px', 'the form has a frame');
  expect(box('form').width >= inner - 2, `form width ${box('form').width} of ${inner}`);
  expect(box('facts').width >= inner - 2, `facts width ${box('facts').width} of ${inner}`);
  expect(box('facts').top - box('form').bottom >= 16, `gap under form ${box('facts').top - box('form').bottom}`);
  expect(box('stage').top - box('facts').bottom >= 16, `gap between stages ${box('stage').top - box('facts').bottom}`);
  expect(box('side-title').left - box('side').left >= 10, `diff padding ${box('side-title').left - box('side').left}`);
  expect(box('after').top - box('buttons').bottom >= 16, `gap under buttons ${box('after').top - box('buttons').bottom}`);
  return failures;
});
await browser.close();
console.log(out.length ? 'FAIL ' + out.join('; ') : 'PASS');
'''


class PortalLayout(unittest.TestCase):
    def test_blocks_are_separated_and_use_the_width(self):
        ran = subprocess.run(["node", "--input-type=module", "-e", SCRIPT], cwd=PORTAL, capture_output=True, text=True)
        self.assertEqual("PASS", ran.stdout.strip(), ran.stdout + ran.stderr[-1500:])


if __name__ == "__main__":
    unittest.main()
