"""Confluxor.app on a Mac with no installation: it prepares and starts a named profile itself, after consent.

The launcher source is compiled with a probe instead of its entry block, so a stand-in host and scripted answers
replace the real installation and the dialogs. Nothing is installed or started. Needs macOS with the Swift toolchain.
Usage: first_launch_check.py
"""
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[3]
SOURCE = ROOT / "deploy/distribution/native/LocalLauncher.swift"
ENTRY = "\nMainActor.assumeIsolated {"

# Answers are consumed in order, one letter per dialog: y accepts, n cancels.
PROBE = r"""
let arguments = CommandLine.arguments
var answers = Array(arguments[2])
let status = openConfluxor(
    host: { hostCommand(URL(fileURLWithPath: arguments[1]), $0) },
    ask: { message, _, button in
        print("ask|\(message)|\(button)")
        return !answers.isEmpty && answers.removeFirst() == "y" },
    openSetup: { print("setup") },
    firstLaunchProfile: "personal")
print("exit|\(status)")
"""

# The stand-in records each command and answers from files beside it. "name.code" is the reply for "local name",
# "named-name.code" for "local --profile personal name". A ".once" file replaces the reply a single time.
HOST = r"""#!/bin/bash
here="$(dirname "$0")"
echo "$*" >> "$here/calls"
name="$2"
[[ $2 == --profile ]] && name="named-$4"
[[ -f $here/$name.once ]] && { rm "$here/$name.once"; echo "Temporary failure." >&2; exit 2; }
[[ -f $here/$name.out ]] && cat "$here/$name.out"
[[ -f $here/$name.err ]] && cat "$here/$name.err" >&2
exit "$(cat "$here/$name.code" 2>/dev/null || echo 0)"
"""

READY = "Confluxor is ready at https://127.0.0.1:5001."
STOPPED = "Local installation prepared and stopped. State is in /x."
NO_DEFAULT = (2, "", "Local status found 1 problem, starting with PROFILE_NOT_FOUND. The services are not confirmed stopped.")
NOT_FOUND = NO_DEFAULT
INCOMPLETE = (2, "", "Local status found 1 problem, starting with CONFIGURATION_INCOMPLETE. The services are stopped.")
DAMAGED = (2, "", "Local status found 1 problem, starting with CONFIGURATION_INVALID. The services are stopped.")
NAMED = "local --profile personal "
SET_UP = "ask|Set up Confluxor?|Set Up"


@unittest.skipUnless(sys.platform == "darwin", "the macOS app can only be built on macOS")
class FirstLaunch(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.temporary = tempfile.TemporaryDirectory()
        cls.work = Path(cls.temporary.name).resolve()
        source = SOURCE.read_text(encoding="utf-8")
        assert source.count(ENTRY) == 1
        (cls.work / "main.swift").write_text(source.split(ENTRY)[0] + PROBE, encoding="utf-8")
        subprocess.run(["/usr/bin/swiftc", "-target", "arm64-apple-macos14.0", "-module-cache-path",
                        str(cls.work / "cache"), str(cls.work / "main.swift"), "-o", str(cls.work / "probe")],
                       check=True, timeout=600)

    @classmethod
    def tearDownClass(cls):
        cls.temporary.cleanup()

    def open_with(self, answers, once=(), **replies):
        folder = Path(tempfile.mkdtemp(dir=self.work))
        host = folder / "ConfluxorHost"
        host.write_text(HOST, encoding="utf-8")
        host.chmod(0o755)
        for name, (code, out, err) in replies.items():
            name = name.replace("named_", "named-")
            (folder / f"{name}.code").write_text(str(code))
            (folder / f"{name}.out").write_text(out)
            (folder / f"{name}.err").write_text(err)
        for name in once:
            (folder / f"{name}.once").write_text("")
        ran = subprocess.run([str(self.work / "probe"), str(host), answers], capture_output=True, text=True, timeout=60)
        calls = (folder / "calls").read_text().splitlines()
        return calls, ran.stdout.splitlines()

    def test_first_launch_prepares_starts_and_opens_the_named_profile_after_consent(self):
        calls, out = self.open_with("y", status=NO_DEFAULT, named_status=NOT_FOUND)
        self.assertEqual(["local status", NAMED + "status", NAMED + "prepare", NAMED + "start", NAMED + "portal"], calls)
        self.assertEqual([SET_UP, "exit|0"], out)

    def test_declining_setup_changes_nothing(self):
        calls, out = self.open_with("n", status=NO_DEFAULT, named_status=NOT_FOUND)
        self.assertEqual(["local status", NAMED + "status"], calls)
        self.assertEqual([SET_UP, "exit|0"], out)

    def test_default_installation_is_opened_as_before(self):
        calls, out = self.open_with("", status=(0, READY, ""))
        self.assertEqual((["local status", "local portal"], ["exit|0"]), (calls, out))

    def test_damaged_default_installation_is_not_replaced(self):
        calls, out = self.open_with("n", status=DAMAGED)
        self.assertEqual(["local status"], calls)
        self.assertEqual("exit|2", out[-1])

    def test_running_named_profile_opens_without_asking(self):
        calls, out = self.open_with("", status=NO_DEFAULT, named_status=(0, READY, ""))
        self.assertEqual(["local status", NAMED + "status", NAMED + "portal"], calls)
        self.assertEqual(["exit|0"], out)

    def test_stopped_named_profile_starts_only_after_consent(self):
        calls, _ = self.open_with("y", status=NO_DEFAULT, named_status=(0, STOPPED, ""))
        self.assertEqual(["local status", NAMED + "status", NAMED + "start", NAMED + "portal"], calls)
        calls, out = self.open_with("n", status=NO_DEFAULT, named_status=(0, STOPPED, ""))
        self.assertEqual(["local status", NAMED + "status"], calls)
        self.assertEqual("exit|0", out[-1])

    def test_unfinished_preparation_is_prepared_again(self):
        calls, _ = self.open_with("y", status=NO_DEFAULT, named_status=INCOMPLETE)
        self.assertEqual(["local status", NAMED + "status", NAMED + "prepare", NAMED + "start", NAMED + "portal"], calls)

    def test_failed_preparation_is_reported_and_can_be_tried_again(self):
        failure = (2, "", "PostgreSQL 17 was not found.")
        calls, out = self.open_with("yn", status=NO_DEFAULT, named_status=NOT_FOUND, named_prepare=failure)
        self.assertEqual(["local status", NAMED + "status", NAMED + "prepare"], calls)
        self.assertEqual([SET_UP, "ask|PostgreSQL 17 was not found.|Try Again", "exit|2"], out)
        calls, out = self.open_with("yyy", once=("named-prepare",), status=NO_DEFAULT, named_status=NOT_FOUND)
        self.assertEqual(["local status", NAMED + "status", NAMED + "prepare", NAMED + "status", NAMED + "prepare",
                          NAMED + "start", NAMED + "portal"], calls)
        self.assertEqual("exit|0", out[-1])


if __name__ == "__main__":
    os.umask(0o077)
    unittest.main()
