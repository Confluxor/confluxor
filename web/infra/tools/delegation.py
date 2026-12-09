"""Compare complete BIND exports, produce an owner-reviewable delegation plan and submit it explicitly."""
import argparse
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import sys
import urllib.error
import urllib.request

import dns.exception
import dns.name
import dns.resolver
import dns.rdatatype
import dns.zone

ZONE = "confluxor.io"
GENERATED = {"DNSKEY", "RRSIG", "NSEC", "NSEC3", "NSEC3PARAM", "CDS", "CDNSKEY"}


def inventory(raw):
    if re.search(r"cf-proxied:true", raw, re.I):
        raise ValueError("Disable proxying on the prepared zone or design a separate migration.")
    origin = dns.name.from_text(ZONE)
    zone = dns.zone.from_text(raw, origin=origin, relativize=False, check_origin=False,
                              allow_include=False, allow_directives={"$ORIGIN", "$TTL"})
    records = []
    for name, rdataset in zone.iterate_rdatasets():
        kind = dns.rdatatype.to_text(rdataset.rdtype)
        if kind in GENERATED or (name == origin and kind in {"SOA", "NS"}):
            continue
        for datum in rdataset:
            records.append({
                "owner": name.canonicalize().to_text(),
                "type": kind,
                "ttl": rdataset.ttl,
                "data": datum.to_text(origin=origin, relativize=False),
                "wire": datum.to_digestable(origin).hex(),
            })
    if not records:
        raise ValueError("A complete nonempty authoritative export is required.")
    return sorted(records, key=lambda r: (r["owner"], r["type"], r["wire"]))


def nslist(values):
    names = [name.lower().rstrip(".") for name in values]
    if len(set(names)) != len(names) or not 2 <= len(names) <= 13:
        raise ValueError("Expected two to thirteen distinct nameservers.")
    if not all(re.fullmatch(r"(?=.{1,253}$)(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,}", n)
               for n in names):
        raise ValueError("Invalid nameserver hostname.")
    return names


def compare(source, candidate):
    def keys(items):
        return {(r["owner"], r["type"], r["wire"], r["ttl"]) for r in items}
    old, new = keys(source), keys(candidate)
    if old != new:
        raise ValueError(f"Reconcile exports first: {len(old-new)} missing/changed, {len(new-old)} new/changed records.")


def write_plan(args):
    source, candidate = inventory(args.source.read_text()), inventory(args.candidate.read_text())
    compare(source, candidate)
    old, new = nslist(args.old_ns), nslist(args.new_ns)
    if set(old) & set(new) or not all(n.endswith(".ns.cloudflare.com") for n in new):
        raise ValueError("Supply the distinct pair of assigned Cloudflare standard nameservers.")
    if any(not re.fullmatch("[a-f0-9]{32}", value) for value in (args.zone_id, args.account_id)):
        raise ValueError("Cloudflare account and zone identification is required.")
    safe_after = datetime.fromisoformat(args.ds_safe_after)
    if safe_after.tzinfo is None or datetime.now(timezone.utc) < safe_after:
        raise ValueError("Wait until the approved DS removal and parent TTL interval have completed.")
    plan = {
        "version": 1, "zone": ZONE, "cloudflare_zone_id": args.zone_id, "cloudflare_account_id": args.account_id,
        "old_ns": old, "new_ns": new, "records": source,
        "source_sha256": digest(args.source.read_bytes()), "candidate_sha256": digest(args.candidate.read_bytes()),
        "ds_safe_after": args.ds_safe_after, "created": datetime.now(timezone.utc).isoformat(),
        "rollback": {"nameservers": old, "restore_from": "source_sha256",
                     "condition": "Keep old DNS populated. Verify DS absence and wait its TTL before reverting NS."},
    }
    content = (json.dumps(plan, indent=2, sort_keys=True) + "\n").encode()
    with args.output.open("xb") as stream:
        stream.write(content)
    print("Review private plan and exports. SHA-256", digest(content))


def digest(raw):
    return hashlib.sha256(raw).hexdigest()


def api(url, token, *, body=None, idempotency=None, plain_text=False):
    headers = {"Authorization": "Bearer " + token}
    if body is not None:
        headers.update({"Content-Type": "application/json", "Idempotency-Key": idempotency})
    req = urllib.request.Request(url, headers=headers, method="GET" if body is None else "PUT",
                                 data=None if body is None else json.dumps(body).encode())
    # Refuse redirects to avoid forwarding authority outside the intended API endpoint.
    class NoRedirect(urllib.request.HTTPRedirectHandler):
        def redirect_request(self, *unused):
            return None
    with urllib.request.build_opener(NoRedirect).open(req, timeout=15) as response:
        if body is not None:
            if response.status != 202:
                raise ValueError("Registrar returned an unexpected status. Inspect the operation before retry.")
            return None
        return response.read().decode() if plain_text else json.load(response)


def preflight(args, content):
    if digest(content) != args.approved_sha256:
        raise ValueError("The supplied digest differs from the reviewed plan.")
    plan = json.loads(content)
    now = datetime.now(timezone.utc)
    age = (now - datetime.fromisoformat(plan["created"])).total_seconds()
    if plan["version"] != 1 or plan["zone"] != ZONE or not (0 <= age <= 86400):
        raise ValueError("Recreate the plan from fresh verified exports (24-hour validity).")
    if now < datetime.fromisoformat(plan["ds_safe_after"]):
        raise ValueError("DS expiry window is still active.")
    if digest(args.source.read_bytes()) != plan["source_sha256"] or digest(args.candidate.read_bytes()) != plan["candidate_sha256"]:
        raise ValueError("An export changed after approval.")
    compare(inventory(args.source.read_text()), inventory(args.candidate.read_text()))
    cf_id = plan["cloudflare_zone_id"]
    if not re.fullmatch("[a-f0-9]{32}", cf_id):
        raise ValueError("Invalid zone ID.")
    result = api(f"https://api.cloudflare.com/client/v4/zones/{cf_id}", os.environ["CLOUDFLARE_API_TOKEN"])
    zone = result["result"]
    if not (result["success"] and zone["name"] == ZONE and zone["id"] == cf_id
            and zone["account"]["id"] == plan["cloudflare_account_id"]
            and sorted(nslist(zone["name_servers"])) == sorted(nslist(plan["new_ns"]))):
        raise ValueError("Live Cloudflare zone differs from the reviewed plan.")
    live_export = api(f"https://api.cloudflare.com/client/v4/zones/{cf_id}/dns_records/export",
                      os.environ["CLOUDFLARE_API_TOKEN"], plain_text=True)
    compare(inventory(args.source.read_text()), inventory(live_export))
    delegation = sorted(nslist([str(rr.target) for rr in dns.resolver.resolve(ZONE + ".", "NS")]))
    if delegation != sorted(nslist(plan["old_ns"])):
        raise ValueError("Current delegation differs. Inspect pending registrar operations before retrying.")
    ds = dns.resolver.resolve(ZONE + ".", "DS", raise_on_no_answer=False)
    if ds.rrset is not None:
        raise ValueError("A live DS exists. The single-signer handover is unsafe.")
    return plan


def main():
    os.umask(0o077)
    parser = argparse.ArgumentParser(description=__doc__)
    modes = parser.add_subparsers(dest="operation", required=True)
    plan = modes.add_parser("plan")
    plan.add_argument("--old-ns", nargs="+", required=True)
    plan.add_argument("--new-ns", nargs="+", required=True)
    plan.add_argument("--account-id", required=True)
    plan.add_argument("--zone-id", required=True)
    plan.add_argument("--ds-safe-after", required=True, help="Owner-verified UTC instant after any old parent DS TTL.")
    plan.add_argument("--output", type=Path, required=True)
    check = modes.add_parser("preflight")
    submit = modes.add_parser("submit")
    for command in (plan, check, submit):
        command.add_argument("--source", type=Path, required=True)
        command.add_argument("--candidate", type=Path, required=True)
    for command in (check, submit):
        command.add_argument("--plan", type=Path, required=True)
        command.add_argument("--approved-sha256", required=True)
    submit.add_argument("--owner-authorised-domain", choices=[ZONE], required=True)
    args = parser.parse_args()
    if args.operation == "plan":
        write_plan(args)
        return
    content = args.plan.read_bytes()
    plan = preflight(args, content)
    if args.operation == "preflight":
        print("Delegation preflight passed. Retain the manual proof of authoritative answers and DS TTL.")
        return
    api(f"https://api.godaddy.com/v3/domains/domain-names/{ZONE}/nameservers",
        os.environ["GODADDY_PAT"], body=plan["new_ns"], idempotency=digest(content))
    print("Registrar accepted the asynchronous change. Verify delegation, DNSSEC, mail and services.")


if __name__ == "__main__":
    try:
        main()
    except urllib.error.HTTPError as err:
        sys.exit(f"Provider returned HTTP {err.code}. Check entitlement, scope and pending operations.")
    except (ValueError, OSError, KeyError, dns.exception.DNSException) as err:
        sys.exit(str(err))
