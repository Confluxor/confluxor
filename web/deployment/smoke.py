"""Read-only live checks. Run only during an authorised deployment."""

import http.client
import re
import socket
import ssl
from pathlib import Path
from urllib.parse import urlsplit

from artifact import DOMAIN, metadata, require, sha


def edge_name(host):
    require(re.fullmatch(r"[a-z0-9]+\.cloudfront\.net", host), "Expected an AWS distribution hostname")
    return host


def request(url, *, edge=None):
    parsed = urlsplit(url)
    cls = http.client.HTTPSConnection if parsed.scheme == "https" else http.client.HTTPConnection
    conn = cls(parsed.hostname, timeout=20)
    try:
        if edge and parsed.hostname in {DOMAIN, "www." + DOMAIN}:
            # Override only the TCP destination. HTTP Host, TLS SNI and certificate
            # validation still use the eventual production hostname.
            sock = socket.create_connection((edge_name(edge), conn.port), timeout=20)
            if parsed.scheme == "https":
                try:
                    sock = ssl.create_default_context().wrap_socket(sock, server_hostname=parsed.hostname)
                except BaseException:
                    sock.close()
                    raise
            conn.sock = sock
        path = parsed.path + ("?" + parsed.query if parsed.query else "")
        conn.request("GET", path, headers={"Accept-Encoding": "identity", "User-Agent": "Orchestrix-Publication-Check/1"})
        response = conn.getresponse()
        data = response.read(4_000_001)
        return response.status, {k.lower(): v for k, v in response.getheaders()}, data
    finally:
        conn.close()


def certificate(host, *, edge=None):
    with socket.create_connection((edge_name(edge) if edge else host, 443), timeout=15) as conn:
        with ssl.create_default_context().wrap_socket(conn, server_hostname=host) as tls:
            names = {value.lower() for kind, value in tls.getpeercert()["subjectAltName"] if kind == "DNS"}
            require({DOMAIN, "www." + DOMAIN} <= names, "Certificate must cover both explicit names")
            require(tls.version() in {"TLSv1.2", "TLSv1.3"}, "Unsupported TLS negotiation")


def verify_headers(headers, expected, route):
    for key, value in expected.items():
        require(headers.get(key.lower()) == value, f"Missing or different {key}: {route}")
    require(headers.get("strict-transport-security", "").lower() == "max-age=31536000", "HSTS required")


def verify(doc, origin, *, fetch=request, check_cert=certificate):
    for hostname in (DOMAIN, "www." + DOMAIN):
        check_cert(hostname)
    home = f"https://{DOMAIN}"
    headers_path = Path(__file__).resolve().parents[1] / "hosting/headers.example"
    expected = dict(line.split(": ", 1) for line in headers_path.read_text().splitlines() if line)
    for path, item in doc["files"].items():
        route = "/" + path.removesuffix("index.html") if path.endswith("index.html") else "/" + path
        status, headers, data = fetch(home + route)
        require(status == 200 and sha(data) == item["sha256"], f"Incorrect deployed bytes or status: {route}")
        require(headers.get("content-type", "").lower() == metadata(path)["type"], f"Incorrect MIME type: {route}")
        require(headers.get("cache-control") == item["cache"], f"Incorrect cache metadata: {route}")
        verify_headers(headers, expected, route)
        require("noindex" not in headers.get("x-robots-tag", "").lower() or path == "404.html",
                "Indexing disabled at edge")
    path = "/features/?check=one&check=two&other=three"
    for before, allowed in [(f"http://{DOMAIN}", {home}), (f"https://www.{DOMAIN}", {home}),
                            (f"http://www.{DOMAIN}", {home, f"https://www.{DOMAIN}"})]:
        status, headers, _ = fetch(before + path)
        require(status in {301, 308} and headers.get("location") in {after + path for after in allowed},
                "Permanent canonical/TLS redirect must preserve path and query")
    missing = "/missing-orchestrix-publication-check/"
    status, headers, data = fetch(home + missing)
    verify_headers(headers, expected, missing)
    require(status == 404 and sha(data) == doc["files"]["404.html"]["sha256"], "Incorrect custom 404")
    require(fetch(f"https://{origin}/index.html")[0] == 403, "Private S3 REST origin must deny anonymous GET")


def check_endpoint(doc, origin, *, edge=None):
    """Use public DNS by default or the selected distribution for a staged check."""
    if doc is None:
        require(request(f"https://{DOMAIN}/", edge=edge)[0] in {403, 404}, "Initial staging withdrawal failed")
        return
    verify(doc, origin, fetch=lambda url: request(url, edge=edge),
           check_cert=lambda host: certificate(host, edge=edge))
