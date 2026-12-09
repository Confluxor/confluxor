"""Activate or restore only the two website traffic RRsets from a privately approved plan."""
import argparse
from datetime import datetime, timezone
import hashlib
import ipaddress
import json
import os
from pathlib import Path
import re
import subprocess
import sys
from urllib import parse, request

DOMAIN = "confluxor.io"
HOSTS = (DOMAIN, "www." + DOMAIN)
HERE = Path(__file__).resolve().parent
WRITABLE = ("name", "type", "content", "ttl", "proxied", "settings", "comment", "tags")
TYPES = ("A", "AAAA", "CNAME")


def require(condition, message):
    if not condition:
        raise ValueError(message)


def save(path, document):
    with path.open("x") as f:
        json.dump(document, f, indent=2, sort_keys=True)
        f.write("\n")


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


class NoRedirect(request.HTTPRedirectHandler):
    def redirect_request(self, *unused):
        return None


def cf(path, body=None):
    req = request.Request("https://api.cloudflare.com/client/v4/zones/" + path,
                          headers={"Authorization": "Bearer " + os.environ["CLOUDFLARE_API_TOKEN"],
                                   "Content-Type": "application/json"},
                          data=json.dumps(body).encode() if body is not None else None)
    with request.build_opener(NoRedirect).open(req, timeout=30) as response:
        result = json.load(response)
    require(result["success"] is True, "Cloudflare operation unsuccessful. Inspect before retry.")
    return result


def records_at_name(zone, host):
    rows = []
    page = 1
    while True:
        query = parse.urlencode({"name.exact": host, "per_page": 100, "page": page,
                                 "include_shadow_metadata": "true"})
        result = cf(zone + "/dns_records?" + query)
        info = result["result_info"]
        require(info["page"] == page and info["count"] == len(result["result"]),
                "Unexpected Cloudflare inventory page")
        rows.extend(result["result"])
        if page >= info["total_pages"]:
            require(len(rows) == len({r["id"] for r in rows}) == info["total_count"],
                    "Routing inventory changed during pagination")
            return rows
        require(info["count"] > 0, "Incomplete Cloudflare record inventory")
        page += 1


def current(zone, account):
    require(all(re.fullmatch(r"[0-9a-f]{32}", v) for v in (zone, account)), "Invalid Cloudflare account or zone")
    z = cf(zone)["result"]
    require((z["name"], z["account"]["id"], z["id"], z["status"], z["type"]) ==
            (DOMAIN, account, zone, "active", "full"), "Active full zone with exact owner required")
    addresses = []
    for host in HOSTS:
        for row in records_at_name(zone, host):
            require(row["name"] == host, "Unexpected Cloudflare record owner")
            require(row["type"] not in ("HTTPS", "SVCB") and not (row["type"] == "NS" and host != DOMAIN),
                    "This owner has delegated or alternative routing. Review it before a traffic change.")
            if row["type"] in TYPES:
                protected = ("auto_added", "managed_by_apps", "managed_by_argo_tunnel", "is_glue",
                             "dead_glue", "shadowed_by", "shadowed_records_count")
                require(row["proxied"] is False and not row.get("private_routing")
                        and not any(row.get("meta", {}).get(k) for k in protected),
                        "A managed or proxied address requires its service-specific migration")
                value = {k: row[k] for k in WRITABLE if k in row}
                if value["type"] == "CNAME":
                    value["content"] = value["content"].lower().rstrip(".")
                else:
                    value["content"] = str(ipaddress.ip_address(value["content"]))
                addresses.append({"id": row["id"], "record": value})
    return sorted(addresses, key=lambda r: r["id"])


def logical(row):
    # The API may fill empty defaults after creating a record.
    cleaned = dict(row)
    if "settings" in cleaned:
        cleaned["settings"] = {k: v for k, v in cleaned["settings"].items()
                               if k not in ("ipv4_only", "ipv6_only", "flatten_cname") or v}
    if cleaned.get("tags"):
        cleaned["tags"] = sorted(cleaned["tags"])
    return {k: v for k, v in cleaned.items() if k not in ("settings", "comment", "tags") or v}


def equivalent(left, right):
    def keys(rows):
        return sorted(json.dumps(logical(row), sort_keys=True) for row in rows)
    return keys(left) == keys(right)


def replacement(live, desired):
    """Keep matching records and their IDs. Delete only displaced address records."""
    remaining = list(desired)
    deletes = []
    for entry in live:
        for i, row in enumerate(remaining):
            if logical(row) == logical(entry["record"]):
                remaining.pop(i)
                break
        else:
            deletes.append({"id": entry["id"]})
    return {"deletes": deletes, "posts": remaining}


def operator_check(plan, phase):
    common = plan["website"]
    cmd = [sys.executable, "-B", str(HERE.parents[1]/"deployment/readiness.py"), phase]
    for key in ("revision", "digest", "bucket", "archive", "distribution", "region", "account"):
        cmd.extend(("--" + key, common[key]))
    out = json.loads(subprocess.check_output(cmd))
    require(out["edge"] == plan["edge"] and out["digest"] == common["digest"]
            and out["phase"] == phase, "Live verification differs from reviewed traffic target")
    return out


def check_logs(plan, args):
    site = plan["website"]
    log = plan["logs"]
    require(digest(args.log_receipt) == log["receipt_sha256"], "Log evidence differs from approved plan")
    cmd = [sys.executable, "-B", str(HERE/"verify_edge_logs.py"),
           "--distribution-id", site["distribution"], "--delivery-id", log["delivery_id"],
           "--bucket", log["bucket"], "--region", site["region"], "--account", site["account"],
           "--kms-key-arn", log["key"], "--recheck", str(args.log_receipt)]
    if args.log_profile:
        env = dict(os.environ, AWS_PROFILE=args.log_profile)
        if getattr(args, "log_config", None):
            env["AWS_CONFIG_FILE"] = str(args.log_config.resolve(strict=True))
            env["AWS_SHARED_CREDENTIALS_FILE"] = os.devnull
        for key in ("AWS_ACCESS_KEY_ID", "AWS_SECRET_ACCESS_KEY", "AWS_SESSION_TOKEN", "AWS_SECURITY_TOKEN"):
            env.pop(key, None)
    else:
        env = os.environ
    subprocess.run(cmd, check=True, env=env)


def plan_traffic(args):
    require(re.fullmatch(r'd[a-z0-9]+\.cloudfront\.net', args.edge) and 60 <= args.ttl <= 86400,
            "Expected the assigned distribution DNS name and approved DNS-only TTL")
    before = current(args.zone, args.cf_account)
    desired = [{"name": host, "type": "CNAME", "content": args.edge, "ttl": args.ttl,
                "proxied": False} for host in HOSTS]
    require(not equivalent([e["record"] for e in before], desired), "Both addresses already match")
    plan = {"schema": 1, "created": datetime.now(timezone.utc).isoformat(), "zone": args.zone,
            "cf_account": args.cf_account, "before": before, "after": desired, "edge": args.edge,
            "website": {k: getattr(args, k) for k in ("revision", "digest", "distribution", "bucket",
                                                      "archive", "account", "region")},
            "logs": {"receipt_sha256": digest(args.log_receipt), "delivery_id": args.delivery_id, "bucket": args.log_bucket, "key": args.kms_key_arn}}
    operator_check(plan, "pre-cutover")
    save(args.plan, plan)
    print("Review the private traffic and rollback plan. SHA-256", digest(args.plan))


def execute(args):
    raw = args.plan.read_bytes()
    require(hashlib.sha256(raw).hexdigest() == args.owner_approved_sha256,
            "Exact approved private traffic plan digest required")
    plan = json.loads(raw)
    require(plan["schema"] == 1 and all(e["record"]["name"] in HOSTS and e["record"]["type"] in TYPES
            for e in plan["before"]), "Invalid rollback record scope")
    require(len(plan["after"]) == 2 and {r["name"] for r in plan["after"]} == set(HOSTS)
            and all(r["type"] == "CNAME" and r["content"] == plan["edge"] and r["proxied"] is False
                    for r in plan["after"]), "Invalid traffic activation scope")
    zone, account = plan["zone"], plan["cf_account"]
    if args.command == "verify":
        require(equivalent([r["record"] for r in current(zone, account)], plan["after"]),
                "Public address records differ from approved cutover")
        return operator_check(plan, "post-cutover")
    rollback = args.command == "restore"
    if rollback:
        require(args.authorise_restore == DOMAIN, "Separate owner authority required to restore DNS")
    else:
        age = datetime.now(timezone.utc) - datetime.fromisoformat(plan["created"])
        require(0 <= age.total_seconds() < 86400, "Traffic plan expired; reconstruct and review it")
        check_logs(plan, args)
        operator_check(plan, "pre-cutover")
    snapshot = current(zone, account)
    actual = [r["record"] for r in snapshot]
    before = [e["record"] for e in plan["before"]]
    target = before if rollback else plan["after"]
    if not equivalent(actual, target):
        require(equivalent(actual, plan["after"]) if rollback else snapshot == plan["before"],
                "Routing records drifted. Refusing to overwrite changes.")
        cf(zone + "/dns_records/batch", replacement(snapshot, target))
    require(equivalent([r["record"] for r in current(zone, account)], target),
            "Submitted routing state is uncertain. Inspect authoritative service before retrying.")
    if rollback:
        return {"status": "previous traffic RRsets restored; verify both old endpoints and DNS propagation"}
    return operator_check(plan, "post-cutover")


def main():
    os.umask(0o077)
    parser = argparse.ArgumentParser(description=__doc__)
    modes = parser.add_subparsers(required=True, dest="command")
    plan = modes.add_parser("plan")
    for name in ("zone", "cf-account", "edge", "bucket", "archive", "distribution", "region", "account",
                 "revision", "digest", "delivery-id", "log-bucket", "kms-key-arn"):
        plan.add_argument("--" + name, required=True)
    plan.add_argument("--log-receipt", required=True, type=Path)
    plan.add_argument("--ttl", type=int, default=300)
    activate = modes.add_parser("activate")
    verify = modes.add_parser("verify")
    restore = modes.add_parser("restore")
    for mode in (plan, activate, verify, restore):
        mode.add_argument("--plan", type=Path, required=True)
        if mode != plan:
            mode.add_argument("--owner-approved-sha256", required=True)
            mode.add_argument("--receipt", required=True, type=Path)
        if mode is activate:
            mode.add_argument("--log-receipt", required=True, type=Path)
            mode.add_argument("--log-profile")
            mode.add_argument("--log-config", type=Path, help="Separate private AWS configuration for the independent audit role")
        if mode is restore:
            mode.add_argument("--authorise-restore", required=True)
    args = parser.parse_args()
    if args.command == "plan":
        plan_traffic(args)
    else:
        require(not args.receipt.exists(), "Choose a new private evidence filename before starting")
        save(args.receipt, execute(args))


if __name__ == "__main__":
    try:
        main()
    except (ValueError, OSError, KeyError, subprocess.CalledProcessError) as err:
        sys.exit(str(err))
