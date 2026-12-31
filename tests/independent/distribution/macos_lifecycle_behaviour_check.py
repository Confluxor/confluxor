"""Run the macOS preinstall and uninstaller against a fake launchd; no host state is touched."""

import importlib.util
from pathlib import Path
import subprocess
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[3]
UNINSTALLER = ROOT / "deploy/distribution/runtime/uninstall-confluxor.command"
DEFAULT = "org.confluxor.local.management"
NAMED = "org.confluxor.local.named.second.management"
OTHER = "org.confluxor.local.named.devtree.management"
DATABASE = "org.confluxor.local.postgres"
SENDER = "org.confluxor.local.sender-subscription"
NAMED_DATABASE = "org.confluxor.local.named.second.postgres"
OTHER_DATABASE = "org.confluxor.local.named.devtree.postgres"


def preinstall_text():
    spec = importlib.util.spec_from_file_location("installers", ROOT / "scripts/distribution/installers.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module.macos_runtime_preinstall()


class Host:
    """A temporary installation whose host and launchd are small shell scripts."""

    def __init__(self, base, jobs, stop_status=0, stop_keeps=False, list_status=0, recorded=False,
                 unreadable=(), vanishing=(), disabled=()):
        self.base = base
        self.users = base / "users"
        self.users.write_text("")
        self.installed = base / "Applications/Confluxor"
        (self.installed / "host").mkdir(parents=True)
        self.jobs = base / "jobs"
        self.calls = base / "calls"
        self.calls.write_text("")
        self.removed = base / "removed"
        self.removed.write_text("")
        other = base / "elsewhere"
        foreign = OTHER.removesuffix("management")

        def program(label):
            if label.endswith(".postgres"):
                return "/opt/postgresql/bin/postgres"
            return f"{other if label.startswith(foreign) else self.installed}/Confluxor.Worker"

        self.jobs.write_text("".join(f"{label} {program(label)}\n" for label in jobs))
        for label in jobs:
            folder = base / "state" / label.rsplit(".", 1)[0] / "profile"
            folder.mkdir(parents=True, exist_ok=True)
            if recorded:
                # What a start leaves beside every job: the program the Worker was started from.
                worker = label.rsplit(".", 1)[0] + ".management"
                (folder / f"{worker}.plist").write_text(
                    f"<array>\n  <string>{program(worker)}</string>\n  <string>manage</string>\n</array>\n")
        self.program("launchctl", f"""
if [[ $1 == asuser ]]; then shift 2; exec "$@"; fi
if [[ $2 == */*/* ]]; then
    if [[ " {" ".join(unreadable)} " == *" ${{2##*/}} "* ]]; then exit 5; fi
    if [[ " {" ".join(vanishing)} " == *" ${{2##*/}} "* ]]; then
        grep -v "^${{2##*/}} " "{self.jobs}" > "{self.jobs}.next" || true
        mv "{self.jobs}.next" "{self.jobs}"
    fi
    line="$(grep "^${{2##*/}} " "{self.jobs}")" || exit 113
    label="${{2##*/}}"
    printf '\\tpath = %s\\n' "{base}/state/${{label%.*}}/profile/$label.plist"
    printf '\\tprogram = %s\\n' "${{line#* }}"
else
    [[ {list_status} == 0 ]] || exit {list_status}
    awk '{{ print "  1 0 " $1 }}' "{self.jobs}"
    for label in {" ".join(disabled)}; do printf '\\t\\t"%s" => disabled\\n' "$label"; done
fi
""")
        self.program("sudo", """
while [[ $1 == -* ]]; do if [[ $1 == -u ]]; then echo "$2" >> "USERS"; shift; fi; shift; done
if [[ $1 == /bin/rm ]]; then echo "$*" >> "REMOVED"; exit 0; fi
case $1 in /usr/sbin/pkgutil) exit 0 ;; esac
exec "$@"
""".replace("REMOVED", str(self.removed)).replace("USERS", str(self.users)))
        self.program("stat", "echo tester")
        self.program("id", "echo 501")
        self.program("uname", "echo 'Darwin arm64'")
        self.program("Applications/Confluxor/host/ConfluxorHost", f"""
echo "$*" >> "{self.calls}"
[[ {stop_status} == 0 ]] || exit {stop_status}
[[ {int(stop_keeps)} == 0 ]] || exit 0
prefix='org\\.confluxor\\.local\\.'
if [[ $2 == --profile ]]; then prefix="${{prefix}}named\\.$3\\."; fi
grep -vE "^$prefix(management|postgres|sender-metered|sender-subscription) " "{self.jobs}" > "{self.jobs}.next" || true
mv "{self.jobs}.next" "{self.jobs}"
""")

    def program(self, name, body):
        path = self.base / name
        path.write_text("#!/bin/bash\n" + body + "\n")
        path.chmod(0o755)

    def run(self, text, answer=""):
        for original, fake in {
            "/bin/launchctl": "launchctl", "/usr/bin/sudo": "sudo", "/usr/bin/stat": "stat",
            "/usr/bin/id": "id", "/usr/bin/uname": "uname",
        }.items():
            text = text.replace(original, str(self.base / fake))
        text = text.replace("/Applications/Confluxor", str(self.installed))
        text = text.replace("sudo ", f"{self.base / 'sudo'} ").replace(f"{self.base}/{self.base}/", f"{self.base}/")
        script = self.installed / "script.sh"
        script.write_text(text)
        return subprocess.run(["bash", str(script)], input=answer, capture_output=True, text=True,
                              check=False, timeout=30)

    def stopped(self):
        return sorted(self.calls.read_text().splitlines())

    def removals(self):
        return self.removed.read_text().splitlines()

    def left(self):
        return [line.split()[0] for line in self.jobs.read_text().splitlines()]


class MacLifecycleBehaviourTests(unittest.TestCase):
    def host(self, jobs, **options):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        return Host(Path(folder.name).resolve(), jobs, **options)

    def scripts(self):
        return {"preinstall": (preinstall_text(), ""),
                "uninstaller": (UNINSTALLER.read_text(encoding="utf-8"), "y\n")}

    def test_every_profile_of_this_installation_is_stopped_and_no_other(self):
        for name, (text, answer) in self.scripts().items():
            with self.subTest(name):
                host = self.host([DEFAULT, NAMED, OTHER])
                result = host.run(text, answer)
                self.assertEqual(0, result.returncode, result.stderr)
                self.assertEqual(["local --profile second stop", "local stop"], host.stopped())
                self.assertEqual([OTHER], host.left())

    def test_services_of_another_installation_do_not_block(self):
        for name, (text, answer) in self.scripts().items():
            with self.subTest(name):
                host = self.host([OTHER])
                result = host.run(text, answer)
                self.assertEqual(0, result.returncode, result.stderr)
                self.assertEqual([], host.stopped())

    def test_a_service_that_cannot_be_stopped_blocks_the_change(self):
        for name, (text, answer) in self.scripts().items():
            with self.subTest(name):
                result = self.host([DEFAULT], stop_status=1).run(text, answer)
                self.assertNotEqual(0, result.returncode)
                self.assertNotIn("was removed", result.stdout)

    def refuses(self, jobs, **options):
        for name, (text, answer) in self.scripts().items():
            with self.subTest(name):
                host = self.host(jobs, **options)
                result = host.run(text, answer)
                self.assertNotEqual(0, result.returncode, result.stdout)
                self.assertEqual([], host.removals())

    def test_jobs_left_by_a_partly_failed_stop_block_the_next_attempt(self):
        for remaining in ([DATABASE], [SENDER], [SENDER, DATABASE], [NAMED_DATABASE]):
            with self.subTest(remaining=remaining):
                self.refuses(remaining, stop_status=1)

    def test_jobs_left_by_a_partly_failed_stop_are_stopped_on_the_next_attempt(self):
        for name, (text, answer) in self.scripts().items():
            with self.subTest(name):
                host = self.host([SENDER, DATABASE, NAMED_DATABASE])
                result = host.run(text, answer)
                self.assertEqual(0, result.returncode, result.stderr)
                self.assertEqual(["local --profile second stop", "local stop"], host.stopped())
                self.assertEqual([], host.left())

    def test_a_job_that_stays_loaded_after_stop_blocks_the_change(self):
        self.refuses([DEFAULT, DATABASE], stop_keeps=True)

    def test_nothing_is_removed_before_the_services_are_stopped(self):
        self.refuses([DEFAULT], stop_status=1)

    def test_services_that_cannot_be_listed_block_the_change(self):
        self.refuses([DEFAULT], list_status=1)

    def test_a_listed_service_whose_details_cannot_be_read_blocks_the_change(self):
        self.refuses([DEFAULT, DATABASE], unreadable=[DEFAULT, DATABASE])

    def test_a_service_that_ends_while_it_is_being_read_does_not_block(self):
        for name, (text, answer) in self.scripts().items():
            with self.subTest(name):
                host = self.host([DEFAULT], vanishing=[DEFAULT])
                result = host.run(text, answer)
                self.assertEqual(0, result.returncode, result.stderr)

    def test_a_service_only_recorded_as_disabled_does_not_block(self):
        for name, (text, answer) in self.scripts().items():
            with self.subTest(name):
                host = self.host([], disabled=[DEFAULT])
                result = host.run(text, answer)
                self.assertEqual(0, result.returncode, result.stderr)
                self.assertEqual([], host.stopped())

    def test_every_job_of_another_installation_is_left_alone(self):
        for name, (text, answer) in self.scripts().items():
            with self.subTest(name):
                host = self.host([OTHER, OTHER_DATABASE])
                result = host.run(text, answer)
                self.assertEqual(0, result.returncode, result.stderr)
                self.assertEqual([], host.stopped())
                self.assertEqual([OTHER, OTHER_DATABASE], host.left())

    def test_a_lone_database_of_another_installation_is_left_running(self):
        for name, (text, answer) in self.scripts().items():
            with self.subTest(name):
                host = self.host([OTHER_DATABASE], recorded=True)
                result = host.run(text, answer)
                self.assertEqual(0, result.returncode, result.stderr)
                self.assertEqual([], host.stopped())
                self.assertEqual([OTHER_DATABASE], host.left())

    def test_a_lone_database_of_this_installation_is_stopped(self):
        for name, (text, answer) in self.scripts().items():
            with self.subTest(name):
                host = self.host([NAMED_DATABASE, OTHER_DATABASE], recorded=True)
                result = host.run(text, answer)
                self.assertEqual(0, result.returncode, result.stderr)
                self.assertEqual(["local --profile second stop"], host.stopped())
                self.assertEqual([OTHER_DATABASE], host.left())

    def test_the_installer_stops_services_as_the_console_user(self):
        host = self.host([DEFAULT])
        result = host.run(preinstall_text())
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(["tester"], host.users.read_text().splitlines())


if __name__ == "__main__":
    unittest.main()
