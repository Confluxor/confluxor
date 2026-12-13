#!/usr/bin/env python3
"""Regression checks for the guarded native replacement diagnostic cleanup."""
from contextlib import closing
from pathlib import Path
import runpy
import select
import subprocess
from types import SimpleNamespace
import unittest
from unittest.mock import MagicMock, Mock, patch

CUSTODY = runpy.run_path(str(Path(__file__).with_name("v09-diagnostic-custody.py")))
find, parse, quiescent, terminate = (CUSTODY[name] for name in ("find", "parse", "quiescent", "terminate"))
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


    def test_lost_or_changed_witness_never_sends_a_signal(self):
        for further_pid in (None, 99):
            with self.subTest(pid=further_pid):
                queue, signals = kernel()
                with patch.dict(terminate.__globals__, select=queue, os=signals, inspect=Mock(return_value=further_pid)):
                    if further_pid is None:
                        terminate(Path("/fixture"), 501, 32)
                    else:
                        with self.assertRaisesRegex(ValueError, "identity changed"):
                            terminate(Path("/fixture"), 501, 32)
                signals.kill.assert_not_called()

    def test_exit_event_prevents_signal_when_a_pid_recurs(self):
        queue, signals = kernel([[], [object()]])
        with patch.dict(terminate.__globals__, select=queue, os=signals, inspect=Mock(return_value=32)):
            with self.assertRaisesRegex(ValueError, "identity changed"):
                terminate(Path("/fixture"), 501, 32)
        signals.kill.assert_not_called()

    def test_exact_process_gets_one_term_and_must_disappear(self):
        for events, future, expected in (([[], [], [object()]], None, True), ([[], [], []], 32, False)):
            with self.subTest(graceful=expected):
                queue, signals = kernel(events)
                with patch.dict(terminate.__globals__, select=queue, os=signals, inspect=Mock(side_effect=[32, future])):
                    if expected:
                        terminate(Path("/fixture"), 501, 32)
                    else:
                        with self.assertRaisesRegex(ValueError, "did not exit"):
                            terminate(Path("/fixture"), 501, 32)
                signals.kill.assert_called_once_with(32, CUSTODY["signal"].SIGTERM)


    def test_native_exit_witness_for_disposable_child(self):
        with subprocess.Popen(["/bin/cat"], stdin=subprocess.PIPE, stdout=subprocess.DEVNULL) as child:
            with closing(select.kqueue()) as queue:
                queue.control([select.kevent(child.pid, filter=select.KQ_FILTER_PROC,
                    flags=select.KQ_EV_ADD | select.KQ_EV_ONESHOT, fflags=select.KQ_NOTE_EXIT)], 0)
                child.stdin.close()
                events = queue.control(None, 1, 3)
                self.assertEqual(len(events), 1)
                self.assertEqual(events[0].ident, child.pid)
                self.assertTrue(events[0].fflags & select.KQ_NOTE_EXIT)
            self.assertEqual(child.wait(), 0)


def kernel(events=None):
    handle = MagicMock()
    handle.control.side_effect = events
    return (SimpleNamespace(kqueue=Mock(return_value=handle), kevent=Mock(),
                            KQ_FILTER_PROC=1, KQ_EV_ADD=2, KQ_EV_ONESHOT=4, KQ_NOTE_EXIT=8),
            SimpleNamespace(kill=Mock()))


if __name__ == "__main__":
    unittest.main()
