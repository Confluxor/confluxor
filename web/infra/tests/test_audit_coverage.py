import importlib.util
import json
from datetime import datetime, timezone
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest import TestCase, mock


def load(name):
    spec = importlib.util.spec_from_file_location(name, Path(__file__).resolve().parents[1]/"tools"/(name+".py"))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


coverage = load("trail_coverage")
op = load("operate")


class CoverageTests(TestCase):
    def test_other_account_stops_before_trail_lookup(self):
        with mock.patch.object(coverage, "aws", return_value={"Account": "222222222222"}) as aws:
            with self.assertRaisesRegex(ValueError, "differs"):
                coverage.discover("111111111111", "eu-west-2")
            aws.assert_called_once_with("eu-west-2", "sts", "get-caller-identity")

    def test_shadow_trail_requires_both_management_directions_and_delivery(self):
        selector = {"EventSelectors": [{"ReadWriteType": "All", "IncludeManagementEvents": True}]}
        trail = {"HomeRegion":"us-west-2","TrailARN":"synthetic-org-trail","IsOrganizationTrail":True,
                 "IncludeGlobalServiceEvents":True,"IsMultiRegionTrail":True}
        for status, expected in (({"IsLogging":True, "LatestDeliveryTime":datetime.now(timezone.utc).isoformat()}, True),
                                 ({"IsLogging":True, "LatestDeliveryTime":"2000-12-09T00:00:00Z"}, False),
                                 ({"IsLogging":True, "LatestDeliveryError":"denied"}, False),
                                 ({"IsLogging":False, "LatestDeliveryTime":"2026-12-09"}, False)):
            with mock.patch.object(coverage, "aws", side_effect=[{"Account":"111111111111"},
                                   {"trailList":[trail]},status,selector]) as aws:
                self.assertEqual(coverage.discover("111111111111", "eu-west-2"), expected)
                self.assertEqual(aws.call_args_list[-1].args[0], "us-west-2")

    def test_exclusions_and_advanced_filters_do_not_certify_full_coverage(self):
        self.assertFalse(coverage.unrestricted({"EventSelectors":[{"ReadWriteType":"All","IncludeManagementEvents":True,
                                         "ExcludeManagementEventSources":["kms.amazonaws.com"]}]}))
        category = {"Field":"eventCategory","Equals":["Management"]}
        selectors = [{"FieldSelectors":[category, {"Field":"readOnly","Equals":[flag]}]} for flag in ("true","false")]
        self.assertTrue(coverage.unrestricted({"AdvancedEventSelectors":selectors}))
        selectors[0]["FieldSelectors"].append({"Field":"eventSource","Equals":["s3.amazonaws.com"]})
        self.assertFalse(coverage.unrestricted({"AdvancedEventSelectors":selectors}))

    def test_all_roots_refuse_deletion_replacement_forgetting_and_deferred_changes(self):
        for root in op.ROOTS.values():
            for actions in (["delete"], ["create","delete"], ["delete","create"], ["forget"]):
                change = {"type":"aws_iam_role", "mode":"managed", "change":{"actions":actions}}
                plan = {"format_version":"1.2", "resource_changes":[change]}
                with mock.patch.object(op.subprocess,"check_output",return_value=json.dumps(plan)):
                    with self.assertRaisesRegex(ValueError,"deletion"):
                        op.check_traffic_plan(root,Path("synthetic-plan"))
        plan = {"format_version":"1.2","resource_changes":[],"deferred_changes":[{}]}
        with mock.patch.object(op.subprocess,"check_output",return_value=json.dumps(plan)), self.assertRaisesRegex(ValueError,"deferred"):
            op.check_traffic_plan(op.ROOTS["bootstrap"], Path("synthetic-plan"))

    def test_implicit_terraform_inputs_cannot_bypass_private_validation(self):
        with TemporaryDirectory() as directory:
            root = Path(directory)
            for key, value in (("TF_VAR_enable_dnssec", "true"), ("TF_CLI_ARGS_plan", "-destroy"),
                               ("TF_WORKSPACE", "other"), ("TF_DATA_DIR", "/tmp/other")):
                with mock.patch.dict(op.os.environ, {key:value}, clear=True), self.assertRaises(ValueError):
                    op.check_operator_environment(root)
            with mock.patch.dict(op.os.environ, {"TF_WORKSPACE":"default"}, clear=True):
                op.check_operator_environment(root)
                (root/"extra.auto.tfvars.json").write_text("{}")
                with self.assertRaisesRegex(ValueError, "automatically"):
                    op.check_operator_environment(root)
