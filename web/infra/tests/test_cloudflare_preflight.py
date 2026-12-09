"""Exercise the existing-zone gate without credentials or network access."""
from pathlib import Path
import sys
from unittest import TestCase, mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))
import cloudflare_preflight as preflight


class CloudflarePreflightTests(TestCase):
    account = "a" * 32
    zone = "b" * 32
    servers = ["one.ns.cloudflare.com", "two.ns.cloudflare.com"]

    def response(self, name, server=None):
        hostnames = ["a0.nic.io", "a2.nic.io"] if name == "io" else self.servers
        return ";; flags: qr aa;\n" + "".join(f"{name}.\t3600 IN NS {host}.\n" for host in hostnames)

    def api(self, path, token):
        return {
            "/user/tokens/verify": {"status": "active"},
            "/zones?name=confluxor.io&match=all": [{
                "account": {"id": self.account}, "id": self.zone, "name": "confluxor.io",
                "status": "active", "type": "full", "name_servers": self.servers,
            }],
            f"/zones/{self.zone}/dns_records?per_page=5": [],
        }[path]

    def test_exact_existing_zone_with_dns_read_and_authoritative_delegation(self):
        with mock.patch.dict(preflight.os.environ, {"CLOUDFLARE_API_TOKEN": "synthetic"}), \
                mock.patch.object(preflight, "get", side_effect=self.api) as query, \
                mock.patch.object(preflight, "dig", side_effect=self.response) as dns:
            self.assertEqual(preflight.verify(self.account, self.zone), {
                "cloudflare_account_id": self.account, "zone_id": self.zone, "nameservers": self.servers,
            })
        self.assertEqual(query.call_count, 3)
        self.assertEqual(dns.call_args_list, [mock.call("io")] + [
            mock.call("confluxor.io", server) for server in ["a0.nic.io", "a2.nic.io", *self.servers]
        ])

    def test_wrong_zone_or_unreadable_records_stop_before_dns(self):
        with mock.patch.dict(preflight.os.environ, {"CLOUDFLARE_API_TOKEN": "synthetic"}), \
                mock.patch.object(preflight, "get", side_effect=self.api) as query, \
                mock.patch.object(preflight, "dig") as dns:
            with self.assertRaisesRegex(ValueError, "does not match"):
                preflight.verify(self.account, "c" * 32)
            query.side_effect = [{"status": "active"}, self.api("/zones?name=confluxor.io&match=all", ""),
                                 ValueError("denied")]
            with self.assertRaisesRegex(ValueError, "denied"):
                preflight.verify(self.account, self.zone)
            dns.assert_not_called()

    def test_mismatched_parent_or_lack_of_authoritative_answer_blocks(self):
        with mock.patch.dict(preflight.os.environ, {"CLOUDFLARE_API_TOKEN": "synthetic"}), \
                mock.patch.object(preflight, "get", side_effect=self.api), \
                mock.patch.object(preflight, "dig") as dns:
            dns.side_effect = [self.response("io"), self.response("confluxor.io"), ""]
            with self.assertRaisesRegex(ValueError, "delegation"):
                preflight.verify()
            dns.side_effect = [self.response("io")] + [self.response("confluxor.io")] * 2 + [
                self.response("confluxor.io").replace("qr aa;", "qr;")
            ]
            with self.assertRaisesRegex(ValueError, "confirm authority"):
                preflight.verify()
