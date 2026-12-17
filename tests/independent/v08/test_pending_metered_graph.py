"""Read the private pending and settled graphs through disposable PostgreSQL."""
import importlib.util
import json
from pathlib import Path
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location(
    "mixed_fixture", Path(__file__).with_name("test_mixed_imported_funding.py"))
mixed = importlib.util.module_from_spec(spec)
spec.loader.exec_module(mixed)
funded, local, wire = mixed.funded, mixed.local, mixed.wire
QWEN = "qwen.qwen3-coder-next"


class PendingRuntime(mixed.MixedRuntime):
    @classmethod
    def prepare(cls, case):
        driver = funded.DRIVER.replace(
            'var baseline = acquisition.Baseline', '''
if (action == "graph")
{
    var intent = acquisition.Intent;
    var pendingGraph = await workflow.ReadGraphPresentationAsync(workspaceId, intent.Task, actor, intent.Run, ct)
        ?? throw new InvalidOperationException("read pending graph");
    Console.WriteLine(JsonSerializer.Serialize(pendingGraph.Value));
    return 0;
}
var baseline = acquisition.Baseline''')
        with patch.object(funded, "DRIVER", driver):
            super().prepare(case)


class PendingGraph(mixed.FirstPassImportedBuild):
    Runtime = PendingRuntime
    test_mixed_first_pass_and_restart = None

    def test_pending_and_settled_across_restart(self):
        with patch.object(local, "MODEL", QWEN):
            self.exercise(False)

    def funded_qualification(self, funding, provider, endpoint, der):
        env, evidence, expires = super().funded_qualification(funding, provider, endpoint, der)
        if funding != "MeteredMonetary":
            return env, evidence, expires
        payload = json.loads(local.base64.b64decode(json.loads(evidence.read_bytes())["payload"]))
        native = payload["native"]
        native.pop("requireInputTokenCount")
        native["privateSettlementPolicy"] = "private-v1-reserve-until-reconciled"
        native["localInputAccounting"] = dict(
            mechanism="private-qwen-converse-wire-utf8-bound-v1", model=QWEN,
            modelRevision=payload["modelRevision"], endpoint=payload["bedrockPricing"]["endpoint"],
            evidenceSha256=wire.digest(b"synthetic framing observation"), expiresAt=payload["expiresAt"],
            framingTokens=64)
        signed = json.dumps(payload).encode()
        digest = wire.digest(signed)
        evidence = evidence.with_name("pending-qualification.json")
        mixed.journey._local_policy(evidence, self.envelope(self.local / "qualifier.pem", signed))
        inventory = Path(env["CONFLUXOR_MANAGEMENT_MODEL_QUALIFICATIONS_FILE"])
        records = json.loads(inventory.read_bytes())
        records["qualifications"][0]["gatewayQualificationSha256"] = digest.lower()
        inventory = inventory.with_name("pending-model.json")
        env["CONFLUXOR_MANAGEMENT_MODEL_QUALIFICATIONS_FILE"] = str(inventory)
        env["CONFLUXOR_MANAGEMENT_MODEL_QUALIFICATIONS_SHA256"] = mixed.journey._local_policy(inventory, records)
        env["qualificationDigest"] = digest
        return env, evidence, expires

    def exercise(self, revise):
        command = self.runtime.command
        self.graph_command = None

        def track(*args, **kwargs):
            if len(args) >= 3 and args[0] == "dotnet" and args[2] == "execute":
                self.graph_command = lambda: command(*args[:2], "graph", *args[3:], **kwargs)
            return command(*args, **kwargs)

        with patch.object(self.runtime, "command", track):
            super().exercise(revise)

    def accepting_sender(self, funding, provider, calls, failures):
        endpoint, der, publish = super().accepting_sender(funding, provider, calls, failures)
        if funding != "MeteredMonetary":
            return endpoint, der, publish

        def read_then_finalize():
            self.assertIsNotNone(self.graph_command)
            first = self.graph_command()
            self.assertEqual(0, first.returncode, "read-only graph driver failed")
            graph = json.loads(first.stdout)
            author = next(row for row in graph["Stages"] if row["Role"] == "author")
            self.assertEqual("PendingReconciliation", author.get("BillingState"))
            self.assertTrue(author["OutcomeVerified"])
            self.assertFalse(author["BillingFinal"])
            self.assertFalse(author["TerminalConfirmed"])
            self.assertEqual("private-v1-reserve-until-reconciled", author["PrivatePolicy"])
            self.assertIsNone(author["Settlement"])
            self.assertIsNone(author["SettledAt"])
            self.assertIsNotNone(author["NonterminalEvent"])
            self.assertEqual((500, 160), (author["ObservedInputTokens"], author["ObservedOutputTokens"]))
            self.assertEqual(calls[0], author["Dispatch"])
            money = [row for row in author["Resources"] if row["Kind"] == "MonetarySpend"]
            self.assertEqual(["Global", "Provider", "Workspace"], sorted(row["Scope"] for row in money))
            self.assertTrue(all((row["Reserved"], row["Held"], row["Actual"]) ==
                                (funded.AMOUNT, funded.AMOUNT, None) for row in money))
            self.assertEqual(1, len(calls))
            publish()

        return endpoint, der, read_then_finalize


if __name__ == "__main__":
    unittest.main(defaultTest="PendingGraph")
