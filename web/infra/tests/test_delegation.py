import hashlib
import importlib.util
from datetime import datetime, timezone
from pathlib import Path
from tempfile import TemporaryDirectory
from types import SimpleNamespace
import unittest
from unittest.mock import patch

path = Path(__file__).resolve().parents[1] / "tools/delegation.py"
spec = importlib.util.spec_from_file_location("delegation", path)
dns = importlib.util.module_from_spec(spec)
spec.loader.exec_module(dns)

ZONE = """$ORIGIN confluxor.io.
$TTL 300
@ IN A 192.0.2.1
@ IN MX 10 mail.example.
@ IN TXT "v=spf1 -all"
_dmarc IN TXT "v=DMARC1;p=reject"
sel._domainkey IN TXT "v=DKIM1; p=example"
@ IN TXT "synthetic-verification"
@ IN CAA 0 issue "amazon.com"
sub IN NS ns1.example.
_svc._tcp IN SRV 10 20 443 mail.example.
"""


class DelegationTests(unittest.TestCase):
    def test_equivalent_exports_reordered(self):
        old = dns.inventory(ZONE)
        new = dns.inventory(ZONE.replace("mail.example.", "MAIL.EXAMPLE."))
        self.assertEqual(9, len(old))
        dns.compare(old, list(reversed(new)))

    def test_each_record_and_ttl_must_survive(self):
        old = dns.inventory(ZONE)
        for i in range(len(old)):
            with self.subTest(record=old[i]["type"]), self.assertRaises(ValueError):
                dns.compare(old, old[:i] + old[i+1:])
        with self.assertRaises(ValueError):
            dns.compare(old, dns.inventory(ZONE.replace("300", "600")))

    def test_apex_nameservers_may_change_delegated_subdomains_may_not(self):
        old = dns.inventory(ZONE + "@ IN NS ns1.example.\n")
        dns.compare(old, dns.inventory(ZONE + "@ IN NS ns.new.example.\n"))
        with self.assertRaises(ValueError):
            dns.compare(old, dns.inventory(ZONE.replace("sub IN NS ns1.example.", "sub IN NS new.example.")))

    def test_forbid_proxy_or_include(self):
        with self.assertRaises(ValueError):
            dns.inventory(ZONE + "; cf-proxied:true")
        with self.assertRaises(dns.dns.exception.DNSException):
            dns.inventory(ZONE + "$INCLUDE elsewhere")

    def test_preflight_requires_fresh_proof_and_rejects_drift(self):
        with TemporaryDirectory() as folder:
            base = Path(folder)
            args = SimpleNamespace(source=base / "source", candidate=base / "target", output=base / "plan",
                                   old_ns=["ns.old.test", "ns2.old.test"],
                                   new_ns=["a.ns.cloudflare.com","b.ns.cloudflare.com"],
                                   account_id="a"*32, zone_id="b"*32,
                                   ds_safe_after=datetime.now(timezone.utc).isoformat())
            args.source.write_text(ZONE)
            args.candidate.write_text(ZONE)
            dns.write_plan(args)
            content = args.output.read_bytes()
            args.approved_sha256 = hashlib.sha256(content).hexdigest()
            metadata = {"success": True, "result":{"account":{"id":args.account_id}, "id":args.zone_id,
                        "name":dns.ZONE, "name_servers":args.new_ns}}
            with patch.dict("os.environ", CLOUDFLARE_API_TOKEN="synthetic"), patch.object(dns,"api",side_effect=[metadata,ZONE]), patch.object(dns.dns.resolver,"resolve", side_effect=[[SimpleNamespace(target=n) for n in args.old_ns], SimpleNamespace(rrset=None)]):
                self.assertEqual(args.old_ns,dns.preflight(args,content)["rollback"]["nameservers"])
            with patch.dict("os.environ", CLOUDFLARE_API_TOKEN="synthetic"), patch.object(dns,"api", side_effect=[metadata,ZONE.replace("192.0.2.1","192.0.2.2")]):
                with self.assertRaises(ValueError):
                    dns.preflight(args,content)
            args.approved_sha256 = "0"*64
            with self.assertRaises(ValueError):
                dns.preflight(args,content)


if __name__ == "__main__":
    unittest.main()
