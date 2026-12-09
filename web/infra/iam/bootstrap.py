"""Render private owner-review files locally. This program makes no AWS requests."""
import argparse
from configparser import ConfigParser
from copy import deepcopy
from datetime import datetime, timedelta, timezone
from hashlib import sha256
import json
import os
from pathlib import Path
import shutil
import re
import sys

from website_profile import PROFILE, ROLE, USER, settings

ROLE_NAMES = {"plan": ROLE, "audit": "confluxor-website-audit-role",
              "recovery": "confluxor-website-recovery-role", "custodian": "confluxor-website-key-custodian-role"}
OPTIONAL = {"custody_model", "notification_email", "key_arns", "edge_ids"}


def compact(obj):
    return json.dumps(obj, separators=(",", ":"), ensure_ascii=True)


def require(value, msg):
    if not value:
        raise ValueError(msg)


def validated(c):
    required = {"account", "prefix", "state_bucket", "region", "trustees"}
    require(isinstance(c, dict) and required <= c.keys() <= required | OPTIONAL, "Invalid IAM configuration fields.")
    account = c["account"]
    require(isinstance(account, str) and re.fullmatch(r"[0-9]{12}", account) and c["region"] == "eu-west-2",
            "Check the private account and London region.")
    require(re.fullmatch(r"[a-z][a-z0-9-]{3,35}[a-z0-9]", c["prefix"]) and
            re.fullmatch(r"[a-z0-9][a-z0-9-]{1,55}[a-z0-9]", c["state_bucket"]),
            "Check the dedicated website prefix and state bucket name.")
    require(len({c["state_bucket"], c["state_bucket"]+"-audit", *(c["prefix"]+"-"+suffix for suffix in
                ("content","archive","logs","evidence"))}) == 6, "State and website bucket names overlap.")
    trustees = c["trustees"]
    require(isinstance(trustees, dict) and set(trustees) == {"audit", "recovery", "custodian"}
            and all(isinstance(v, str) for v in trustees.values()), "Supply the three website role trust principals.")
    model = c.get("custody_model", "separate-principals")
    require(model in ("single-owner", "separate-principals"), "Choose a supported website custody model.")
    expected_count = 1 if model == "single-owner" else 3
    require(len({v.lower() for v in trustees.values()}) == expected_count,
            "Single-owner custody uses one exact owner principal. Separate-principal custody uses three exact principals.")
    protected = {USER, *ROLE_NAMES.values(), c["prefix"]+"-deployment-role", c["prefix"]+"-evidence-access",
                 "orchestrix-operator", "orchestrix-upload", "orchestrix-verify", "orchestrix-retention", "orchestrix-app"}
    for principal in trustees.values():
        require(re.fullmatch(rf"arn:aws:iam::{account}:(?:role|user)/[A-Za-z0-9_+=,.@/-]+", principal)
                and principal.split("/")[-1].lower() not in protected
                and not any(x in principal.lower() for x in ["orchestrix-verification", "orchestrix-website-", "/aws-service-role/"]),
                "Trust must identify an exact same-account owner or trustee principal outside website and product service identities.")
    if "notification_email" in c:
        require(re.fullmatch(r"[A-Za-z0-9_.+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", c["notification_email"]),
                "Invalid notification address.")
    keys=c.get("key_arns", {})
    require(isinstance(keys, dict) and keys.keys() <= {"state", "evidence", "alerts"} and
            len(set(keys.values())) == len(keys), "Invalid or reused KMS key bindings.")
    for name, arn in keys.items():
        region = "us-east-1" if name == "alerts" else "eu-west-2"
        require(re.fullmatch(rf"arn:aws:kms:{region}:{account}:key/[a-f0-9]{{8}}(?:-[a-f0-9]{{4}}){{3}}-[a-f0-9]{{12}}", arn),
                "Invalid KMS key ARN, region or account.")
    ids = c.get("edge_ids", {})
    require(isinstance(ids, dict) and ids.keys() <= {"distribution", "origin_access_control", "cache_policy",
            "headers_policy", "delivery", "certificate"} and all(isinstance(v, str) and
            re.fullmatch(r"[A-Za-z0-9_-]{1,128}", v) for v in ids.values()), "Invalid edge resource identifiers.")
    return c


def policy(statements):
    return {"Version": "2012-10-17", "Statement": statements}


def shards(statements):
    """IAM counts characters after removing whitespace. Leave room below the 6144 limit."""
    batch = []
    for entry in statements:
        require(len(compact(policy([entry]))) <= 6000, "Single IAM statement exceeds a policy shard.")
        if batch and len(compact(policy(batch+[entry]))) > 6000:
            yield policy(batch)
            batch = []
        batch.append(entry)
    if batch:
        yield policy(batch)


def render(c, until=None, key_creation=False):
    from hosting_permissions import policies as hosting
    from storage_permissions import policies as storage
    from delegation_permissions import policies as delegation
    validated(c)
    groups = {name: [] for name in [*ROLE_NAMES, "apply", "custodian_create"]}
    for pack in (storage(c), hosting(c), delegation(c)):
        for name, entries in pack.items():
            groups[name].extend(deepcopy(entry) for entry in entries)
    documents = {}
    counts = dict.fromkeys(ROLE_NAMES, 0)
    for group, entries in groups.items():
        role = {"apply": "plan", "custodian_create": "custodian"}.get(group, group)
        for entry in entries:
            entry.pop("Sid", None)
            if group in ("apply", "custodian_create") and entry["Effect"] == "Allow":
                deadline = entry.setdefault("Condition", {}).setdefault("DateLessThan", {})
                deadline["aws:CurrentTime"] = until or "2000-01-01T00:00:00Z"
        documents[group] = list(shards(entries))
        counts[role] += len(documents[group])
    require(max(counts.values()) <= 10, "Role exceeds the default managed-policy attachment quota.")
    from terraform_owner import configuration
    return configuration(c, documents=documents, role_names=ROLE_NAMES, until=until, key_creation=key_creation)


def window(until, plan, accepted):
    if not any((until, plan, accepted)):
        return None
    require(all((until, plan, accepted)), "Opening a write window requires an expiry, saved plan and approved SHA-256.")
    require(sha256(plan.read_bytes()).hexdigest() == accepted, "Plan differs from owner-approved digest.")
    instant = datetime.strptime(until, "%Y-%m-%dT%H:%M:%SZ").replace(tzinfo=timezone.utc)
    now = datetime.now(timezone.utc)
    require(now < instant <= now+timedelta(hours=4), "Use a future UTC expiry within four hours.")
    return until


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--config", type=Path, required=True)
    ap.add_argument("--out", type=Path, required=True, help="New private directory outside Git")
    ap.add_argument("--apply-until")
    ap.add_argument("--key-creation", action="store_true", help="Also open the independent key custodian creation window")
    ap.add_argument("--approved-plan", type=Path)
    ap.add_argument("--approved-plan-sha256")
    args = ap.parse_args()
    os.umask(0o077)
    c = validated(json.loads(args.config.read_text()))
    until = window(args.apply_until, args.approved_plan, args.approved_plan_sha256)
    require(not args.key_creation or until, "Key creation requires a separately approved timed window.")
    stack = render(c, until, args.key_creation)
    body = compact(stack)+"\n"
    out = args.out.resolve()
    repo = Path(__file__).resolve().parents[3]
    require(not out.is_relative_to(repo) and not args.config.resolve().is_relative_to(repo),
            "Private inputs and output belong outside the checkout.")
    out.mkdir(mode=0o700, parents=True, exist_ok=False)
    (out/"owner-iam.tf.json").write_text(body)
    shutil.copyfile(Path(__file__).resolve().parents[1]/"bootstrap/.terraform.lock.hcl", out/".terraform.lock.hcl")
    review = deepcopy(stack["resource"])
    for resources in review.values():
        for resource in resources.values():
            for field in ("policy", "assume_role_policy"):
                if field in resource:
                    resource[field] = json.loads(resource[field])
    (out/"review.json").write_text(json.dumps({
        "source_sha256": sha256(body.encode()).hexdigest(),
        "apply_until": until,
        "key_creation_requested": args.key_creation,
        "resources": review
    }, indent=2)+"\n")
    cfg = ConfigParser(interpolation=None)
    cfg.read_dict(settings(c["account"]))
    with (out/"aws-config").open("x") as dest:
        cfg.write(dest)
    print(f"Generated owner Terraform source SHA-256 {sha256(body.encode()).hexdigest()}.")
    print("Website infrastructure profile:", PROFILE)


if __name__ == "__main__":
    try:
        main()
    except (OSError, KeyError, TypeError, ValueError) as e:
        sys.exit(str(e))
