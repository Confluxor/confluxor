"""Use the same installed workflow database for exact client review, quota changes and reporting."""
from datetime import datetime, timedelta, timezone
import unittest
import uuid

from test_v06_clients_postgresql import IntegratedClients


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
        status, summary = self.api("GET", f"{root}/activity/self?fromUtc={start}&toUtc={until}")
        self.assertEqual(200, status)
        self.assertEqual(summary, self.cli("usage", start, until))
        completed = next(row for row in summary["modes"] if row["mode"] in (1, "Build"))
        self.assertEqual(1, completed["distinctCompleted"])


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([SharedClientBalances("test_client_quota_conflict_and_reporting")])
