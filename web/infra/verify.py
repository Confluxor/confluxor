"""Verify Terraform and DNS with synthetic inputs in a temporary copy; no account access."""
import argparse
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory

BASE = Path(__file__).resolve().parent
ROOTS = ("bootstrap", "dns-bootstrap", "environments/production")
# Resource-specific inventory for review. A matched finding remains visible and
# needs its disposition in FINDINGS.md independently of deterministic test status.
SCANNED_FINDINGS = {
    ("AWS-0089", "LOW", "modules/bucket/main.tf", address + ".aws_s3_bucket.this")
    for address in ("module.state", "module.state_logs", "module.evidence", "module.site.module.content",
                    "module.site.module.archive", "module.monitoring.module.logs")
} | {
    ("AWS-0010", "MEDIUM", "modules/site/main.tf", "module.site.aws_cloudfront_distribution.site"),
    ("AWS-0014", "MEDIUM", "bootstrap/evidence.tf", "aws_cloudtrail.log_access"),
    ("AWS-0162", "LOW", "bootstrap/evidence.tf", "aws_cloudtrail.log_access"),
}


def check_scan(root, report):
    results = report["Results"]
    if not set(ROOTS).issubset({r["Target"] for r in results}):
        raise ValueError("Trivy did not scan all three root modules.")
    observed = []
    for result in results:
        for finding in result.get("Misconfigurations", []):
            source = result["Target"]
            metadata = finding["CauseMetadata"]
            lines = (root/source).read_text().splitlines()[:metadata["StartLine"]]
            declaration = next((line for line in reversed(lines) if line.startswith("resource ")), "")
            resource = re.match(r'resource "([^"]+)" "([^"]+)"', declaration)
            if not resource:
                raise ValueError(f"Cannot identify scanner resource in {source}.")
            modules = [o["Resource"] for o in reversed(metadata.get("Occurrences", [])) if o["Resource"].startswith("module.")]
            address = ".".join(modules + list(resource.groups()))
            entry = (finding["ID"], finding["Severity"], source, address)
            print("Trivy finding:", *entry)
            observed.append(entry)
    if len(observed) != len(SCANNED_FINDINGS) or set(observed) != SCANNED_FINDINGS:
        raise ValueError("Raw Trivy inventory changed. Review every occurrence against the exact resource.")
    print(f"Trivy reported {len(observed)} findings. Risk decisions and live verification remain separate.")


def inspect_state(resources):
    key = resources["aws_kms_key.state"]
    encryption = resources["module.state.aws_s3_bucket_server_side_encryption_configuration.this"]["rule"][0]
    if not encryption["bucket_key_enabled"] or encryption["apply_server_side_encryption_by_default"] != [
        {"sse_algorithm": "aws:kms", "kms_master_key_id": key["arn"]}
    ]:
        raise ValueError("State bucket requires its own KMS key with bucket keys enabled.")
    state_policy = json.loads(resources["module.state.aws_s3_bucket_policy.this"]["policy"])
    statements = {s["Sid"]: s for s in state_policy["Statement"]}
    expected = {
        "RequireExactStateKey": {"s3:x-amz-server-side-encryption-aws-kms-key-id": key["arn"]},
        "RequireStateEncryption": {"s3:x-amz-server-side-encryption": "aws:kms"},
    }
    for sid, condition in expected.items():
        statement = statements[sid]
        if (statement["Effect"], statement["Principal"], statement["Action"], statement["Resource"],
            statement["Condition"]) != ("Deny", "*", "s3:PutObject", "arn:aws:s3:::synthetic-state-example/*",
                                        {"StringNotEquals": condition}):
            raise ValueError("All state objects and lockfiles must require the precise state key.")
    logging = resources["aws_s3_bucket_logging.state"]
    if (logging["bucket"], logging["target_bucket"]) != ("synthetic-state-example", "synthetic-state-example-audit"):
        raise ValueError("State audit storage must be independent of production.")
    check_delivery(resources["module.state_logs.aws_s3_bucket_policy.this"]["policy"],
                   "synthetic-state-example", "synthetic-state-example-audit", "state/")


    inspect_evidence(resources)


def inspect_evidence(resources):
    bucket = "arn:aws:s3:::example-pub-evidence"
    account = "111111111111"
    trail_arn = f"arn:aws:cloudtrail:eu-west-2:{account}:trail/example-pub-log-access"
    source_arn = f"arn:aws:logs:us-east-1:{account}:delivery-source:example-pub-access"
    key = resources["aws_kms_key.evidence"]
    rules = resources["module.evidence.aws_s3_bucket_server_side_encryption_configuration.this"]["rule"][0]
    if not (key["enable_key_rotation"] and key["deletion_window_in_days"] == 30
            and rules["bucket_key_enabled"] is False
            and rules["apply_server_side_encryption_by_default"] == [{"sse_algorithm": "aws:kms", "kms_master_key_id": key["arn"]}]):
        raise ValueError("Evidence must use a rotating CMK with per-object encryption context.")
    policy = {s["Sid"]: s for s in json.loads(key["policy"])["Statement"]}
    admin = policy["Custodians"]
    reader = policy["ReadEvidenceThroughS3"]
    if not ("kms:PutKeyPolicy" in admin["Action"] and set(admin["Action"]).isdisjoint({"kms:*", "kms:Decrypt", "kms:CreateGrant"})
            and reader["Action"] == "kms:Decrypt" and admin["Principal"]["AWS"] != reader["Principal"]["AWS"]
            and reader["Condition"] == {"StringEquals": {"kms:ViaService": "s3.eu-west-2.amazonaws.com"},
                                        "StringLike": {"kms:EncryptionContext:aws:s3:arn": bucket + "/*"}}
            and policy["RootRecovery"]["Condition"] == {"StringEquals": {"aws:PrincipalType": "Account"}}
            and policy["TrailDelivery"]["Condition"]["StringEquals"]["aws:SourceArn"] == trail_arn
            and policy["EdgeDelivery"]["Condition"]["StringEquals"] == {"aws:SourceArn": source_arn, "aws:SourceAccount": account}):
        raise ValueError("Evidence custody, object reading and log delivery must remain separately scoped.")
    trail = resources["aws_cloudtrail.log_access"]
    if not (trail["enable_logging"] and trail["enable_log_file_validation"] and trail["kms_key_id"] == key["arn"]
            and trail["s3_bucket_name"] == "example-pub-evidence" and trail["s3_key_prefix"] == "trail"):
        raise ValueError("S3 access events require an enabled, signed, separately encrypted trail.")
    selectors = {s["name"]: {f["field"]: f for f in s["field_selector"]} for s in trail["advanced_event_selector"]}
    raw = selectors["AllS3LogLandingAndEdgeObjectAccess"]
    terminal = selectors["TrailEvidenceAccessExceptDelivery"]
    if not (set(raw) == {"eventCategory", "resources.type", "resources.ARN"}
            and set(terminal) == set(raw) | {"eventName"}
            and all(s["eventCategory"]["equals"] == ["Data"] and s["resources.type"]["equals"] == ["AWS::S3::Object"]
                    for s in selectors.values())
            and set(raw["resources.ARN"]["starts_with"]) == {"arn:aws:s3:::synthetic-state-example-audit/",
                        "arn:aws:s3:::example-pub-logs/", bucket + f"/AWSLogs/{account}/CloudFront/"}
            and terminal["resources.ARN"]["starts_with"] == [bucket + "/trail/"]
            and terminal["eventName"]["not_equals"] == ["PutObject"]):
        raise ValueError("Collect both landing buckets and edge evidence without recursively collecting trail writes.")
    storage = {s["Sid"]: s for s in json.loads(resources["module.evidence.aws_s3_bucket_policy.this"]["policy"])["Statement"]}
    if not (storage["OnlyReadersGet"]["Condition"]["ArnNotEquals"]["aws:PrincipalArn"] == reader["Principal"]["AWS"]
            and storage["ProtectEvidenceVersions"]["Effect"] == "Deny"
            and storage["TrailOnlyWriter"] == {"Sid": "TrailOnlyWriter", "Effect": "Deny", "Principal": "*",
                 "Action": "s3:PutObject", "Resource": bucket + "/trail/*",
                 "Condition": {"StringNotEquals": {"aws:PrincipalServiceName": "cloudtrail.amazonaws.com"}}}
            and storage["EdgeWrite"]["Resource"] == bucket + f"/AWSLogs/{account}/CloudFront/*"):
        raise ValueError("Only the audit readers can retrieve evidence. Only CloudTrail may write its excluded prefix.")
    lifecycle = resources["aws_s3_bucket_lifecycle_configuration.evidence"]["rule"]
    expiries = {r["filter"][0]["prefix"]: r["expiration"][0]["days"] for r in lifecycle if r["id"] != "remove-expired-markers"}
    if expiries != {"trail/": 90, f"AWSLogs/{account}/CloudFront/": 30}:
        raise ValueError("Signed evidence and viewer logs need their separately bounded retention.")

    topic = f"arn:aws:sns:eu-west-2:{account}:example-pub-evidence-access"
    event = resources["aws_cloudwatch_event_rule.sensitive_access"]
    pattern = json.loads(event["event_pattern"])
    detail = pattern["detail"]
    if not (pattern["account"] == [account] and pattern["source"] == ["aws.s3"]
            and pattern["detail-type"] == ["AWS API Call via CloudTrail"]
            and detail["eventCategory"] == ["Data"] and detail["eventSource"] == ["s3.amazonaws.com"]
            and set(detail["requestParameters"]["bucketName"]) ==
            {"synthetic-state-example-audit", "example-pub-logs", "example-pub-evidence"}
            and detail["$or"] == [{"errorCode": [{"exists": True}]},
                                  {"eventName": ["DeleteObject", "DeleteObjects", "DeleteObjectVersion"]},
                                  {"eventName": ["GetObject"], "requestParameters": {"key": [{"prefix": "trail/"}]}}]):
        raise ValueError("Sensitive alerts must match only the selected website data events.")
    target = resources["aws_cloudwatch_event_target.evidence_alert"]
    role = resources["aws_iam_role.evidence_alert"]
    trust = json.loads(role["assume_role_policy"])["Statement"]
    grant = json.loads(resources["aws_iam_role_policy.evidence_alert"]["policy"])["Statement"]
    key_grant = policy["PublishAlertThroughSNS"]
    if not (trust == [{"Effect": "Allow", "Principal": {"Service": "events.amazonaws.com"},
                       "Action": "sts:AssumeRole", "Condition": {"ArnEquals": {"aws:SourceArn": event["arn"]},
                       "StringEquals": {"aws:SourceAccount": account}}}]
            and grant == [{"Effect": "Allow", "Action": "sns:Publish", "Resource": topic}]
            and key_grant["Principal"] == {"AWS": role["arn"]}
            and set(key_grant["Action"]) == {"kms:Decrypt", "kms:GenerateDataKey"}
            and key_grant["Condition"] == {"StringEquals": {"kms:ViaService": "sns.eu-west-2.amazonaws.com",
                                                             "kms:EncryptionContext:aws:sns:topicArn": topic}}
            and target["role_arn"] == role["arn"] and target["arn"] == topic and target["rule"] == event["name"]
            and target["input_transformer"][0]["input_paths"] == {"operation": "$.detail.eventName",
                                                                  "time": "$.time", "id": "$.detail.eventID"}
            and resources["aws_sns_topic.evidence_alert"]["kms_master_key_id"] == key["arn"]
            and resources["aws_sns_topic_subscription.evidence_alert"]["topic_arn"] == topic):
        raise ValueError("Alert delivery must use the single rule, sanitised message, dedicated role and encrypted topic.")


def check_delivery(policy, source, sink, prefix):
    expected = {
        "Effect": "Allow",
        "Principal": {"Service": "logging.s3.amazonaws.com"},
        "Action": "s3:PutObject",
        "Resource": f"arn:aws:s3:::{sink}/{prefix}*",
        "Condition": {"ArnEquals": {"aws:SourceArn": f"arn:aws:s3:::{source}"},
                      "StringEquals": {"aws:SourceAccount": "111111111111"}},
    }
    statements = json.loads(policy)["Statement"]
    if expected not in [{k: v for k, v in statement.items() if k != "Sid"} for statement in statements]:
        raise ValueError(f"Access log delivery grant is missing for {source}.")


def inspect_production(resources):
    acl = resources["aws_wafv2_web_acl.edge"]
    rule, = acl["rule"]
    rate, = rule["statement"][0]["rate_based_statement"]
    if not (acl["scope"] == "CLOUDFRONT" and acl["default_action"][0]["allow"]
            and rate["aggregate_key_type"] == "IP" and rate["limit"] == 2000 and rate["evaluation_window_sec"] == 300
            and rule["action"][0]["block"][0]["custom_response"][0]["response_code"] == 429
            and acl["visibility_config"][0]["cloudwatch_metrics_enabled"]
            and not acl["visibility_config"][0]["sampled_requests_enabled"]
            and resources["module.site.aws_cloudfront_distribution.site"]["web_acl_id"] == acl["arn"]):
        raise ValueError("The exact distribution must enforce a measurable, bounded, source-IP rate rule.")
    budget = resources["module.monitoring.aws_budgets_budget.monthly"]
    alerts = {(r["notification_type"],r["threshold"]) for r in budget["notification"]}
    expected = {("ACTUAL",50),("ACTUAL",80),("ACTUAL",100),("FORECASTED",100)}
    if budget["limit_amount"] != "75" or alerts != expected:
        raise ValueError("Mock plan lacks the required budget threshold and alerts.")
    fields = resources["module.monitoring.aws_cloudwatch_log_delivery.edge"]["record_fields"]
    if "sc-status" not in fields or set(fields) & {"c-ip","cs(Cookie)","cs(Referer)","cs-uri-query"}:
        raise ValueError("Access logging policy differs from approved fields.")
    destination = resources["module.monitoring.aws_cloudwatch_log_delivery_destination.s3"]
    if (destination["output_format"] != "w3c" or "x-edge-request-id" not in fields or
            destination["delivery_destination_configuration"][0]["destination_resource_arn"] != "arn:aws:s3:::example-pub-evidence"):
        raise ValueError("Log delivery must use standard W3C.")
    if resources["module.monitoring.aws_cloudwatch_metric_alarm.errors"]["metric_name"] != "5xxErrorRate":
        raise ValueError("Distribution 5xx alarm is absent.")
    key = resources["module.monitoring.aws_kms_key.alerts"]
    service = json.loads(key["policy"])["Statement"][1]
    if not (key["enable_key_rotation"] and key["deletion_window_in_days"] == 30
            and service["Principal"] == {"Service": "cloudwatch.amazonaws.com"}
            and set(service["Action"]) == {"kms:Decrypt", "kms:GenerateDataKey*"}
            and service["Condition"]["ArnEquals"]["aws:SourceArn"].endswith(":alarm:example-pub-edge-5xx")
            and service["Condition"]["StringEquals"]["aws:SourceAccount"] == "111111111111"):
        raise ValueError("Alarm key must restrict service access to the one approved alarm.")
    if resources["module.monitoring.aws_sns_topic.ops"]["kms_master_key_id"] != key["arn"]:
        raise ValueError("Alarm topic must actually use the reviewed alert key.")
    topic_policy = json.loads(resources["module.monitoring.aws_sns_topic_policy.ops"]["policy"])
    if not any(s["Effect"] == "Allow" and s["Action"] == "sns:Publish"
               and s["Principal"] == service["Principal"] and s["Condition"] == service["Condition"]
               for s in topic_policy["Statement"]):
        raise ValueError("Alarm and SNS delivery permissions must agree.")
    for source in ("content", "archive"):
        logging = resources[f'aws_s3_bucket_logging.site["{source}"]']
        check_delivery(resources["module.monitoring.module.logs.aws_s3_bucket_policy.this"]["policy"],
                       "example-pub-" + source, "example-pub-logs", f"s3/{source}/")
        if ((logging["bucket"], logging["target_bucket"]) != ("example-pub-" + source, "example-pub-logs")
                or logging["target_prefix"] != f"s3/{source}/"):
            raise ValueError("Site S3 access logs need distinct source prefixes.")
    rules = resources["module.monitoring.aws_s3_bucket_lifecycle_configuration.logs"]["rule"]
    if not any(rule["expiration"] and rule["expiration"][0].get("days") == 30
               and rule["noncurrent_version_expiration"][0]["noncurrent_days"] == 1 for rule in rules):
        raise ValueError("Site logs require 30-day retention plus old-version expiration.")


def inspect_tests(cwd, env, expected_count):
    command = ["terraform", "test", "-no-color", "-json", "-verbose"]
    checked = cwd.name == "dns-bootstrap"
    summaries = []
    with subprocess.Popen(command, stdout=subprocess.PIPE, cwd=cwd, env=env, text=True) as proc:
        for line in proc.stdout:
            event = json.loads(line)
            if event.get("type") == "diagnostic":
                print(event["@message"])
            if event.get("type") == "test_summary":
                summaries.append(event["test_summary"])
                print(event["@message"])
            if event.get("type") != "test_plan" or event.get("@testrun") not in {"initial_plan", "state_backend_controls"}:
                continue
            resources = {r["address"]:r["change"]["after"] for r in event["test_plan"]["resource_changes"]}
            if event["@testrun"] == "state_backend_controls":
                inspect_state(resources)
                checked = True
                continue
            inspect_production(resources)
            checked = True
        expected = {"status": "pass", "passed": expected_count, "failed": 0, "errored": 0, "skipped": 0}
        if proc.wait() != 0 or not checked or summaries != [expected]:
            raise ValueError(f"{cwd.name} mock tests differ from mandatory inventory: {summaries}")
    if cwd.name == "production":
        print("Independent mock-plan monitoring and budget assertions passed.")


def verify_owner_iam(work, env, run, owner_scan_dir):
    """Validate both generated Terraform roots with the locked, mocked AWS provider."""
    source = BASE / "iam"
    # Synthetic identities only. No owner inputs or local provider configuration enter these plans.
    inputs = work / "identity.json"
    shutil.copyfile(source / "config.example.json", inputs)
    sample = work / "synthetic.approved.plan"
    sample.write_bytes(b"offline owner IAM qualification")
    from datetime import datetime, timedelta, timezone
    from hashlib import sha256
    expiry = (datetime.now(timezone.utc) + timedelta(hours=1)).strftime("%Y-%m-%dT%H:%M:%SZ")
    for elevated in (False, True):
        root = work / ("owner-apply" if elevated else "owner-plan")
        cmd = [sys.executable, "-B", str(source / "bootstrap.py"), "--config", str(inputs), "--out", str(root)]
        if elevated:
            cmd.extend(["--apply-until", expiry, "--approved-plan", str(sample), "--approved-plan-sha256",
                        sha256(sample.read_bytes()).hexdigest(), "--key-creation"])
        run(cmd, work)
        test = root / "owner.tftest.hcl"
        test.write_text('mock_provider "aws" {}\nrun "scope" {\n  command = plan\n}\n')
        run(["terraform","init","-backend=false","-lockfile=readonly","-no-color"], root)
        run(["terraform","validate","-no-color"], root)
        result = subprocess.check_output(["terraform","test","-json","-verbose"], text=True, env=env, cwd=root)
        events = [json.loads(row) for row in result.splitlines()]
        summary = [v["test_summary"] for v in events if v.get("type")=="test_summary"]
        if summary != [{"status":"pass","passed":1,"failed":0,"errored":0,"skipped":0}]:
            raise ValueError("Incomplete generated IAM Terraform mock result")
        plan, = [v["test_plan"] for v in events if v.get("type")=="test_plan"]
        resets = {r["address"]:r["change"] for r in plan["resource_changes"] if r["mode"]=="managed"}
        if any(change["actions"] != ["create"] for change in resets.values()):
            raise ValueError("Unexpected initial IAM Terraform change")
        if resets["aws_iam_user.operator"]["after"]["name"] != "confluxor-website-operator":
            raise ValueError("Initial IAM plan does not create the dedicated user")
        for group in ("apply", "custodian_create"):
            if (f"aws_iam_role_policy_attachment.{group}_1" in resets) != elevated:
                raise ValueError("Incorrect privileged role attachments in generated IAM plan")
        print("Generated IAM Terraform mock passed:", root.name)
        # Scan the Terraform source alone. Human review metadata is private documentation.
        scan_root = work / (root.name + "-scan")
        scan_root.mkdir()
        shutil.copyfile(root/"owner-iam.tf.json", scan_root/"owner-iam.tf.json")
        report = work / (root.name + ".json")
        run(["trivy", "config", "--skip-check-update", "--cache-dir", str(work/"cache"),
             "--ignorefile", "", "--format", "json", "--output", str(report), "."], scan_root)
        if owner_scan_dir:
            with (owner_scan_dir / report.name).open("xb") as dest:
                dest.write(report.read_bytes())
        findings = [f for r in json.loads(report.read_text()).get("Results", [])
                    for f in r.get("Misconfigurations", [])]
        if sorted((f["ID"], f["Severity"]) for f in findings) != [("AWS-0143","LOW"),("AWS-0342","MEDIUM")]:
            raise ValueError("Generated owner IAM scan differs from the reviewed occurrence register")
        for f in findings:
            address = f["CauseMetadata"]["Resource"]
            if f["ID"] == "AWS-0143":
                if address != "aws_iam_user.operator":
                    raise ValueError("Unexpected direct IAM user grant")
            else:
                doc = json.loads(resets[address]["after"]["policy"])
                delegates = [x for x in doc["Statement"] if "iam:PassRole" in x["Action"]]
                target = "arn:aws:iam::111111111111:role/confluxor-website-evidence-access"
                if len(delegates) != 1 or delegates[0]["Resource"] != target or delegates[0]["Condition"] != {
                    "DateLessThan":{"aws:CurrentTime":expiry if elevated else "2000-01-01T00:00:00Z"},
                    "StringEquals":{"iam:PassedToService":"events.amazonaws.com"}
                }:
                    raise ValueError("Unexpected generated PassRole delegation scope")
            print(f"Owner IAM {root.name}: {f['ID']} {f['Severity']} {address}")



def verify(mirror, scan_report=None, owner_scan_dir=None):
    if owner_scan_dir:
        owner_scan_dir.mkdir(mode=0o700, exist_ok=False)
    for binary in ("terraform", "trivy", "node"):
        if not shutil.which(binary):
            raise ValueError(f"{binary} must be installed before verification.")
    viewer = subprocess.run(["node", "--test-reporter=tap", "--test", str(BASE/"tests/viewer.test.mjs")],
                            capture_output=True, text=True)
    print(viewer.stdout, end="")
    print(viewer.stderr, end="", file=sys.stderr)
    viewer.check_returncode()
    totals = dict(re.findall(r"^# (tests|pass|fail|skipped|cancelled|todo) (\d+)$", viewer.stdout, re.M))
    if totals != {"tests": "3", "pass": "3", "fail": "0", "skipped": "0", "cancelled": "0", "todo": "0"}:
        raise ValueError(f"Viewer tests differ from mandatory inventory: {totals}")
    subprocess.run([sys.executable, "-B", str(BASE.parent/"scripts/strict-unittest.py"), str(BASE/"tests"), "66"], check=True)
    with TemporaryDirectory(prefix="website-infra-") as folder:
        work = Path(folder)
        root = work/"web/infra"
        # Only copy configuration inputs needed for mock tests. Live tfvars,
        # backend overrides, state, approval receipts and installer caches stay outside.
        for source in BASE.rglob("*"):
            relative = source.relative_to(BASE)
            if set(relative.parts) & {".terraform", "private"} or source.name == "backend.local.tf":
                continue
            if source.is_file() and (source.suffix in {".tf", ".tftpl"} or source.name.endswith((".tftest.hcl", ".terraform.lock.hcl"))):
                target = root/relative
                target.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(source,target)
        headers = root.parent/"hosting/headers.example"
        headers.parent.mkdir()
        shutil.copyfile(BASE.parent/"hosting/headers.example", headers)
        env = {k:v for k,v in os.environ.items() if not k.startswith(("AWS_", "TF_", "CLOUDFLARE_", "GODADDY_"))}
        env.update(AWS_EC2_METADATA_DISABLED="true", AWS_CONFIG_FILE=os.devnull, AWS_SHARED_CREDENTIALS_FILE=os.devnull)
        cli = work/"terraform.rc"
        config = "disable_checkpoint = true\n"
        if mirror:
            config += "provider_installation {\n filesystem_mirror {\n path = " + json.dumps(str(mirror.resolve())) + "\n }\n}\n"
        cli.write_text(config)
        env["TF_CLI_CONFIG_FILE"] = str(cli)
        def run(command, cwd=root):
            subprocess.run(command, cwd=cwd, env=env, check=True)
        run(["terraform","fmt","-check","-recursive"])
        for directory in ROOTS:
            cwd = root/directory
            run(["terraform","init","-backend=false","-lockfile=readonly","-no-color"], cwd)
            run(["terraform","validate","-no-color"], cwd)
            inspect_tests(cwd, env, {"bootstrap": 3, "dns-bootstrap": 1, "environments/production": 7}[directory])
        version = subprocess.check_output(["trivy","--version"], env=env, text=True)
        if "Version: 0.77.0" not in version:
            raise ValueError("This scanner policy requires Trivy 0.77.0.")
        verify_owner_iam(work, env, run, owner_scan_dir)
        # Pin embedded rules, never load external policies or the operator's cache.
        report = work/"scan.json"
        run(["trivy","config","--skip-check-update","--cache-dir",str(work/"cache"),
             "--skip-dirs","**/.terraform","--ignorefile","","--format","json",
             "--output",str(report),"."])
        if scan_report:
            with scan_report.open("xb") as target:
                target.write(report.read_bytes())
        check_scan(root,json.loads(report.read_text()))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--provider-mirror", type=Path, help="Local trusted registry mirror for a disconnected run.")
    parser.add_argument("--owner-scan-dir", type=Path, help="New private directory for the two unsuppressed generated IAM scan reports.")
    parser.add_argument("--scan-report", type=Path, help="Save the unfiltered synthetic scan to a new private file.")
    try:
        args = parser.parse_args()
        verify(args.provider_mirror, args.scan_report, args.owner_scan_dir)
    except (ValueError, OSError, subprocess.CalledProcessError) as err:
        sys.exit(str(err))
