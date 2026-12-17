"""Check private final billing in the authenticated graph after restart."""
import importlib.util
import json
from pathlib import Path
import unittest
from unittest.mock import patch
import uuid

spec = importlib.util.spec_from_file_location(
    "held_review_fixture", Path(__file__).with_name("test_held_review_export.py"))
held = importlib.util.module_from_spec(spec)
spec.loader.exec_module(held)


class FinalGraphChecks:
    def exercise(self, revise):
        command = self.runtime.command

        def read(*args, **kwargs):
            result = command(*args, **kwargs)
            if len(args) < 3 or args[0] != "dotnet" or args[2] != "export" or result.returncode:
                return result
            exported = json.loads(result.stdout.splitlines()[-1])
            author = next(row for row in exported["Stages"] if row["Role"] == "author")
            if not author["TerminalConfirmed"]:
                self.assertIsNone(author.get("FinalDebit"))
                return result

            fresh = command(*args[:2], "graph", *args[3:], **kwargs)
            self.assertEqual(0, fresh.returncode)
            graph = json.loads(fresh.stdout.splitlines()[-1])
            roles = {"author", "author-revision"} if revise else {"author"}
            authors = [row for row in graph["Stages"] if row["Role"] in roles]
            self.assertEqual(roles, {row["Role"] for row in authors})
            for row in authors:
                self.assertEqual(("Settled", True, True, True, "private-v1-reserve-until-reconciled"),
                    (row.get("BillingState"), row.get("OutcomeVerified"), row.get("BillingFinal"),
                     row["TerminalConfirmed"], row.get("PrivatePolicy")))
                self.assertEqual((500, 160, .001, "fixture-price-v1"),
                    (row.get("ObservedInputTokens"), row.get("ObservedOutputTokens"),
                     row.get("FinalDebit"), row.get("PriceVersion")))
                self.assertEqual(row["Settlement"], row.get("ProviderRequest"))
                self.assertTrue(row["SettledAt"])
                self.assertTrue(row.get("NonterminalEvent"))
                self.assertNotEqual(row["Settlement"], row["NonterminalEvent"])
                self.assertTrue(all(resource["Held"] == 0 for resource in row["Resources"]))
            if not revise:
                self.assert_unverifiable_debit_hidden(author, command, args, kwargs)
            return result

        with patch.object(self.runtime, "command", read):
            super().exercise(revise)

    def assert_unverifiable_debit_hidden(self, author, command, args, kwargs):
        directory = Path(self.runtime.base_catalog["outputDirectory"])
        name = uuid.UUID(author["Dispatch"]).hex
        inbox = directory / f"{name}.dedicated-metered-debit-inbox"
        retained = directory / f"{name}.dedicated-metered-debit"
        originals = {}
        try:
            for path in (inbox, retained):
                if path.exists():
                    hidden = path.with_suffix(path.suffix + ".fixture-hidden")
                    path.rename(hidden)
                    originals[path] = hidden
            self.assertTrue(originals)
            fresh = command(*args[:2], "graph", *args[3:], **kwargs)
            self.assertEqual(0, fresh.returncode)
            graph = json.loads(fresh.stdout.splitlines()[-1])
            row = next(stage for stage in graph["Stages"] if stage["Role"] == "author")
            self.assertEqual(author["Settlement"], row["Settlement"])
            self.assertIsNone(row.get("BillingFinal"))
            self.assertIsNone(row.get("FinalDebit"))
            self.assertIsNone(row.get("PriceVersion"))
        finally:
            for path, hidden in originals.items():
                hidden.rename(path)


class FinalFirstPass(FinalGraphChecks, held.HeldReviewExport):
    pass


class FinalRevision(FinalGraphChecks, held.HeldRevisionExport):
    pass


if __name__ == "__main__":
    unittest.main(defaultTest=("FinalFirstPass", "FinalRevision"))
