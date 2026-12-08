"""Use the same installed workflow database for exact client review, quota changes and reporting."""
import base64
import hashlib
import json
import subprocess
from datetime import datetime, timedelta, timezone
import unittest
import uuid

from test_v06_clients_postgresql import IntegratedClients


BROWSER = r"""
const assert = require("node:assert/strict");
const {createHash, randomUUID} = require("node:crypto");
const {readFileSync} = require("node:fs");
const {chromium} = require(process.env.PLAYWRIGHT_MODULE);
const {origin, issuer, workspace, token, spki, from, until, expected} = JSON.parse(readFileSync(0, "utf8"));
assert.equal(new URL(origin).hostname, "127.0.0.1");
assert.equal(new URL(issuer).hostname, "issuer.fixture.invalid");
(async () => {
  const browser = await chromium.launch({args: ["--ignore-certificate-errors-spki-list=" + spki]});
  try {
    const context = await browser.newContext({serviceWorkers: "block"});
    let challenge;
    const code = randomUUID();
    await context.route("**/*", async route => {
      const request = route.request();
      const url = new URL(request.url());
      if (url.origin === origin) return route.continue();
      if (url.origin !== new URL(issuer).origin) return route.abort();
      const headers = {"Access-Control-Allow-Origin": origin};
      if (url.pathname === "/discovery") return route.fulfill({headers, json: {
        issuer, authorization_endpoint: issuer + "authorize", token_endpoint: issuer + "token",
        code_challenge_methods_supported: ["S256"]
      }});
      if (url.pathname === "/authorize") {
        assert.equal(url.searchParams.get("code_challenge_method"), "S256");
        challenge = url.searchParams.get("code_challenge");
        const callback = new URL("/team/callback", origin);
        callback.search = new URLSearchParams({state: url.searchParams.get("state"), code});
        return route.fulfill({contentType: "text/html",
          body: "<script>location.replace(" + JSON.stringify(callback.href) + ")</script>"});
      }
      if (url.pathname === "/token") {
        const form = new URLSearchParams(request.postData());
        assert.equal(form.get("code"), code);
        assert.equal(createHash("sha256").update(form.get("code_verifier")).digest("base64url"), challenge);
        return route.fulfill({headers, json: {access_token: token, token_type: "Bearer"}});
      }
      return route.abort();
    });
    const page = await context.newPage();
    await page.goto(origin + "/team");
    const activate = async id => { await page.locator(id).focus(); await page.keyboard.press("Enter"); };
    await activate("#login");
    await page.getByRole("status").filter({hasText: "Signed in. Select your workspace."}).waitFor();
    await page.locator("#workspace").fill(workspace);
    await activate("#select-workspace");
    await page.getByRole("heading", {name: "Current membership", exact: true}).waitFor();
    await page.locator("#from").fill(from);
    await page.locator("#to").fill(until);
    await activate("#usage");
    await page.getByRole("heading", {name: "Completed tasks by mode"}).waitFor();
    const chart = await page.locator("#results meter").evaluateAll(meters =>
      Object.fromEntries(meters.map(meter => [meter.getAttribute("aria-label").split(":")[0], meter.value])));
    assert.deepEqual(chart, expected);
    await activate("#logout");
    assert.equal(await page.locator("#results meter").count(), 0);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error.name); process.exitCode = 1; });
"""

class SharedClientBalances(IntegratedClients):
    log_directory = "v06/shared-client-balances"

    def test_client_quota_conflict_and_reporting(self):
        super().test_shared_run_across_restart()
        root = f"/api/v1/workspaces/{self.workspace}"
        balance = f"{root}/members/{self.owner}/balance"
        adjustments = f"{root}/members/{self.owner}/credit-adjustments"
        status, opening = self.api("GET", balance, subject="admin")
        self.assertEqual(200, status)
        command = dict(version=opening["version"], operation=str(uuid.uuid4()), change=1, usd=2,
                       reason="Synthetic top-up for client parity")
        self.assertIn(self.api("POST", adjustments, command)[0], (401, 404))
        status, receipt = self.api("POST", adjustments, command, subject="admin")
        self.assertEqual(200, status)
        self.assertEqual(opening["balance"], receipt["before"])
        self.assertEqual(receipt["before"]["availableUsd"] + 2, receipt["after"]["availableUsd"])
        self.assertEqual(opening["version"] + 1, receipt["version"])
        stale = dict(command, operation=str(uuid.uuid4()))
        self.assertEqual(409, self.api("POST", adjustments, stale, subject="admin")[0])
        self.assertEqual((200, {"version": receipt["version"], "balance": receipt["after"]}),
                         self.api("GET", balance, subject="admin"))
        self.assertEqual(self.api("GET", root + "/balance")[1], self.cli("balance"))

        today = datetime.now(timezone.utc).date()
        start = (today - timedelta(days=1)).isoformat() + "T00:00:00Z"
        until = (today + timedelta(days=1)).isoformat() + "T00:00:00Z"
        before = datetime.now(timezone.utc)
        status, summary = self.api("GET", f"{root}/activity/self?fromUtc={start}&toUtc={until}")
        self.assertEqual(200, status)
        cli_summary = self.cli("usage", start, until)
        after = datetime.now(timezone.utc)
        api_as_of, cli_as_of = (datetime.fromisoformat(payload["balanceAsOfUtc"]) for payload in (summary, cli_summary))
        self.assertEqual(timedelta(0), api_as_of.utcoffset())
        self.assertEqual(timedelta(0), cli_as_of.utcoffset())
        self.assertTrue(before <= api_as_of <= cli_as_of <= after)
        without_freshness = lambda payload: {key: value for key, value in payload.items() if key != "balanceAsOfUtc"}
        self.assertEqual(without_freshness(summary), without_freshness(cli_summary))
        completed = next(row for row in summary["modes"] if row["mode"] in (1, "Build"))
        self.assertEqual(1, completed["distinctCompleted"])
        mode_names = {0: "Analyze", 1: "Build", 2: "Assist"}
        expected = {mode_names.get(row["mode"], row["mode"]): row["distinctCompleted"]
                    for row in summary["modes"]}
        public = self.openssl("x509", "-in", str(self.tls_cert), "-pubkey", "-noout")
        der = self.openssl("pkey", "-pubin", "-outform", "DER", data=public)
        request = {"origin": f"https://127.0.0.1:{self.web_port}", "issuer": "https://issuer.fixture.invalid/",
                   "workspace": self.workspace, "token": self.jwt("owner"),
                   "spki": base64.b64encode(hashlib.sha256(der).digest()).decode(),
                   "from": start[:10], "until": until[:10], "expected": expected}
        browser = subprocess.run(["node", "-e", BROWSER], input=json.dumps(request),
                                 capture_output=True, text=True, timeout=120)
        self.assertEqual(0, browser.returncode, "Installed portal and API/CLI usage totals differ or were unavailable.")


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([SharedClientBalances("test_client_quota_conflict_and_reporting")])
