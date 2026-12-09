"""Verify the existing website zone, token and DNS delegation without writes."""
import argparse
import json
import os
from pathlib import Path
import re
import subprocess
import sys
from urllib.error import URLError
from urllib.request import HTTPRedirectHandler, Request, build_opener

DOMAIN = "confluxor.io"
API = "https://api.cloudflare.com/client/v4"


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


def get(path, token):
    request = Request(API + path, headers={"Authorization": f"Bearer {token}"})
    try:
        with build_opener(NoRedirect()).open(request, timeout=15) as response:
            document = json.load(response)
        if document["success"] is not True:
            raise ValueError
        return document["result"]
    except (URLError, TimeoutError, KeyError, ValueError, UnicodeError):
        raise ValueError("Cloudflare read failed. Check the existing token's status and zone permissions.") from None


def names(text, owner):
    return {
        host.lower().rstrip(".")
        for host in re.findall(rf"^{re.escape(owner)}\.\s+\d+\s+IN\s+NS\s+([^\s]+)", text, re.M | re.I)
    }


def dig(owner, server=None):
    query = [owner, "NS", "+time=3", "+noall", "+comments", "+answer", "+authority"]
    if server is None:
        command = ["dig", *query, "+tries=1"]
        result = subprocess.run(command, text=True, capture_output=True, check=True)
        if "status: NOERROR," not in result.stdout:
            raise ValueError(f"No verified NS response for {owner} from the configured resolver.")
        return result.stdout

    if not re.fullmatch(r"[a-z0-9][a-z0-9.-]+\.[a-z]{2,}", server):
        raise ValueError("Invalid authoritative nameserver.")
    command = ["dig", "-4", "@" + server, *query, "+tries=2", "+norecurse"]
    for transport in (("+notcp", "+ignore"), ("+tcp",)):
        try:
            result = subprocess.run(
                [*command, *transport], text=True, capture_output=True, check=True, timeout=8
            )
        except (subprocess.CalledProcessError, subprocess.TimeoutExpired):
            continue
        if re.search(r"flags:[^;]*\btc\b", result.stdout):
            continue
        # A definitive bad response cannot be replaced by a later favourable one.
        if "status: NOERROR," not in result.stdout:
            raise ValueError(f"No verified NS response for {owner} from {server}.")
        return result.stdout
    raise ValueError(f"No complete IPv4 DNS response for {owner} from {server} after UDP and TCP.")


def verify(account=None, zone_id=None):
    token = os.environ.get("CLOUDFLARE_API_TOKEN", "")
    if not token or any(character.isspace() for character in token):
        raise ValueError("Load the existing Cloudflare token locally into CLOUDFLARE_API_TOKEN.")
    if get("/user/tokens/verify", token).get("status") != "active":
        raise ValueError("The existing Cloudflare user token is inactive.")
    zones = get(f"/zones?name={DOMAIN}&match=all", token)
    if len(zones) != 1:
        raise ValueError("Expected one existing Cloudflare zone for the exact domain.")
    zone, = zones
    observed_account, observed_zone = zone["account"]["id"], zone["id"]
    if (zone["name"] != DOMAIN or zone["type"] != "full" or zone["status"] != "active"
            or not all(re.fullmatch(r"[a-f0-9]{32}", value) for value in (observed_account, observed_zone))
            or (account is not None and account != observed_account)
            or (zone_id is not None and zone_id != observed_zone)):
        raise ValueError("The active Cloudflare zone does not match the approved website inputs.")
    assigned = {name.lower().rstrip(".") for name in zone["name_servers"]}
    if len(assigned) < 2 or any(not name.endswith(".ns.cloudflare.com") for name in assigned):
        raise ValueError("Expected the assigned Cloudflare nameservers.")
    get(f"/zones/{observed_zone}/dns_records?per_page=5", token)
    parents = names(dig("io"), "io")
    if len(parents) < 4 or any(names(dig(DOMAIN, parent), DOMAIN) != assigned for parent in sorted(parents)):
        raise ValueError("The authoritative .io delegation does not match the assigned Cloudflare nameservers.")
    for server in sorted(assigned):
        response = dig(DOMAIN, server)
        if not re.search(r"flags:[^;]*\baa\b", response) or names(response, DOMAIN) != assigned:
            raise ValueError("A Cloudflare server did not confirm authority for the exact zone.")
    return {"cloudflare_account_id": observed_account, "zone_id": observed_zone, "nameservers": sorted(assigned)}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True, help="New private file for the verified zone identifiers")
    args = parser.parse_args()
    os.umask(0o077)
    try:
        result = verify()
        with args.out.open("x") as output:
            json.dump(result, output, indent=2)
            output.write("\n")
    except (KeyError, OSError, TypeError, ValueError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"Cloudflare verification failed: {error}\n")
    print("Cloudflare token, zone and authoritative DNS verified. No writes were made.")
