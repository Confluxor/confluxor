#!/usr/bin/env python3
"""Regression checks for the guarded native replacement diagnostic cleanup."""
from pathlib import Path
import runpy
import unittest

CUSTODY = runpy.run_path(str(Path(__file__).with_name("v09-diagnostic-custody.py")))
find, parse, quiescent = (CUSTODY[name] for name in ("find", "parse", "quiescent"))
ASSEMBLY = (0x10, 20, "/fixture/diagnostic.dll")
LOG = (0x10, 21, "/fixture/repro.log")
MAPPED = "p32\ncdotnet\nu501\nftxt\nD0x10\ni20\nn/fixture/diagnostic.dll\n"
STDOUT = "f1\nD0x10\ni21\nn/fixture/repro.log\n"
STDERR = STDOUT.replace("f1", "f2", 1)


class DiagnosticCustodyChecks(unittest.TestCase):
    def test_verified_absence_ignores_log_wrapper_and_unrelated_mapping(self):
        data = parse("p32\ncbash\nu501\n" + STDOUT + STDERR +
                     "p33\ncdotnet\nu501\nftxt\nD0x10\ni20\nn/other/diagnostic.dll\n")
        self.assertIsNone(find(data, ASSEMBLY, LOG, 501))
        self.assertIsNone(find({}, ASSEMBLY, LOG, 501))

    def test_exact_mapping_and_both_output_descriptors_discover_current_pid(self):
        data = parse((MAPPED + STDOUT + STDERR).replace("p32", "p78", 1))
        self.assertEqual(find(data, ASSEMBLY, LOG, 501), 78)

    def test_changed_log_inode_owner_or_second_matching_process_refuses(self):
        for data in (MAPPED + STDOUT, MAPPED + STDOUT + STDERR.replace("i21", "i22"),
                     MAPPED.replace("u501", "u502") + STDOUT + STDERR,
                     MAPPED + STDOUT + STDERR + MAPPED.replace("p32", "p78") + STDOUT + STDERR):
            with self.subTest(data=data), self.assertRaisesRegex(ValueError, "custody"):
                find(parse(data), ASSEMBLY, LOG, 501)

    def test_closed_loopback_and_local_wakeup_descriptors_are_quiescent(self):
        sockets = parse("p32\ncdotnet\nu501\nf1\nPTCP\nn[::127.0.0.1]:51695->127.0.0.1:51691\n"
                        "TST=CLOSED\nTQR=0\nf2\nPUDP\nn127.0.0.1:54576->127.0.0.1:42\n")
        self.assertIsNone(quiescent(sockets[32]["files"]))

    def test_live_tcp_alternate_udp_or_non_loopback_refuses(self):
        for protocol, state, peer in (("TCP", "ESTABLISHED", "127.0.0.1:51700"),
                                      ("TCP", "CLOSED", "192.0.2.1:51700"),
                                      ("UDP", "", "127.0.0.1:43")):
            with self.subTest(protocol=protocol, state=state, peer=peer), self.assertRaises(ValueError):
                quiescent([{"P": protocol, "state": state, "n": "127.0.0.1:51600->" + peer}])
        with self.assertRaises(ValueError):
            quiescent([{"P": "TCP", "state": "LISTEN", "n": "127.0.0.1:51600"}])


if __name__ == "__main__":
    unittest.main()
