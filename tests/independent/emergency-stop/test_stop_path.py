"""The administrator's emergency stop while real calls run through all parts of the personal ChatGPT sender.

macOS only. It uses the fixture of personal-sender/WholePath/test_whole_path.py: the guard, the proof, the sender, the permit ledger and
the native library are real, and OpenAI is a stand-in. This program plays launchctl, so a "bootout" ends the real programs and a
"bootstrap" starts them. NOT shown here: the real launchd, a real reboot and three real accounts.

Usage: test_stop_path.py --library BRIDGE --library-sha256 HEX --openssl OPENSSL --openssl-sha256 HEX
Needs Python with OpenSSL 3.5 or later. It takes about one minute.
"""
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("whole_path", HERE.parent / "personal-sender/WholePath/test_whole_path.py")
whole = importlib.util.module_from_spec(spec)
spec.loader.exec_module(whole)
need, wait = whole.need, whole.wait
GUARD, SENDER = "org.confluxor.credential-guard", "org.confluxor.personal-sender"


class Mac:
    """launchctl, and the settings that the installer would write."""

    def __init__(self, world):
        self.world, self.disabled, self.commands, self.before = world, set(), [], {}
        self.route = world.facts(world.last)["binding"]["routeSha256"]
        me, folder = os.geteuid(), world.folder
        self.guard, self.sender = folder / "installer/stop-guard.json", folder / "installer/stop-sender.json"
        self.guard.write_text(json.dumps({"version": 1, "ownerUserId": me, "senderUserId": 451, "guardUserId": 450, "socketDirectory": str(folder / "owner"),
            "signInDirectory": str(folder / "signin"), "proofKeyDirectory": str(folder / "proofkey"), "ownerApprovalKey": world.approval_key,
            "proof": {"deployment": whole.DEPLOYMENT, "profile": whole.PROFILE, "provider": "chatgpt-direct", "model": whole.MODEL, "routeSha256": self.route,
                "destination": "https://api.openai.com/v1/responses", "senderDirectory": str(world.program), "tlsHelperFile": "/usr/bin/true",
                "networkLimitFile": str(world.limit)}}))
        self.sender.write_text(json.dumps({"version": 1, "purpose": "confluxor-personal-sender-service-v1", "deployment": whole.DEPLOYMENT, "profile": whole.PROFILE,
            "ownerUserId": me, "senderUserId": 451, "guardUserId": 450, "senderDirectory": str(folder / "senderhome"), "guardSocketDirectory": str(folder / "gate")}))

    def program(self, service):
        return self.world.guard if service == GUARD else self.world.sender

    def runs(self, service):
        return self.program(service).process.poll() is None

    def start(self, service):
        if service in self.disabled or self.runs(service):
            return 5
        self.world.start_guard(self.route) if service == GUARD else self.world.start_sender()
        return 0

    def restart(self):
        """A restart of the Mac: macOS asks everything to end, and afterwards launchd starts what is not disabled."""
        for service in (GUARD, SENDER):
            if self.runs(service):
                self.program(service).stop()
        for service in (GUARD, SENDER):
            self.start(service)

    def launchctl(self, command):
        service = Path(command[-1]).name.removesuffix(".plist")
        self.commands.append(f"{command[0]} {service}")
        self.before.pop(self.commands[-1], lambda: None)()
        if command[0] in ("disable", "enable"):
            (self.disabled.add if command[0] == "disable" else self.disabled.discard)(service)
            return 0
        if command[0] == "bootout":
            if not self.runs(service):
                return 3
            self.program(service).stop()
            return 0
        return self.start(service) if command[0] == "bootstrap" else 0 if self.runs(service) else 113

    def run(self, verb, minutes=0):
        command = ["dotnet", str(HERE / "EmergencyStopChecks/bin/Debug/net10.0/Confluxor.CredentialGuard.Checks.dll"),
                   "command", verb, str(self.guard), str(self.sender), str(minutes)]
        with subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True) as program:
            for line in program.stdout:
                answer = json.loads(line)
                if "done" in answer:
                    return answer
                program.stdin.write(f"{self.launchctl(answer['launchctl'])}\n")
                program.stdin.flush()
        raise AssertionError("the command did not answer")


def withdraw_during_calls(world):
    world.prove()
    mac = world.mac = Mac(world)
    world.old = world.last
    call, waiting = world.start("HOLD stop"), world.prepare("announced before the stop")

    def still_running():
        # The first command to macOS. The sender still runs, and only its own check refuses.
        world.refused_unsent("announced before the stop", "ended-before-claim", waiting)
        need(world.openai.named("HOLD stop")[0]["ended"] is None, "the open call ended too early")

    def guard_gone():
        wait(lambda: world.openai.named("HOLD stop")[0]["ended"], "the open call stayed open", 3)
        world.uncertain(call, "HOLD stop")
    mac.before = {f"disable {GUARD}": still_running, f"bootout {SENDER}": guard_gone}
    answer = mac.run("withdraw")
    need(answer == {"done": True, "problems": []} and not mac.before, answer)
    need(not mac.runs(GUARD) and not mac.runs(SENDER) and (world.folder / "senderhome/withdrawn").is_file(), "not stopped")


def a_restart_does_not_bring_it_back(world):
    mac = world.mac
    mac.restart()
    need(not mac.runs(GUARD) and not mac.runs(SENDER), "started")
    # Even when somebody starts both by hand, there is no sign-in, and the sender still refuses.
    world.start_guard(mac.route)
    world.start_sender()
    wait(lambda: world.status()["state"] == "signed-out", "the earlier sign-in is still there")
    need(world.renew() == "unavailable", "a proof")
    # Its own process: this Worker has no proof, so the earlier one goes straight to the sender.
    world.refused_unsent("after the restart", "ended-before-claim", proof=world.old)
    answer = mac.run("reactivate", 60)
    need(not answer["done"] and (world.folder / "senderhome/withdrawn").is_file(), answer)  # The guard runs.
    need(mac.run("withdraw") == {"done": True, "problems": []}, "the second withdrawal")


def reactivation_needs_the_time_and_the_owner(world):
    mac = world.mac
    need(not mac.run("reactivate", 14)["done"] and not mac.runs(SENDER) and not mac.runs(GUARD), "too early")
    answer = mac.run("reactivate", 16)
    need(answer == {"done": True, "problems": []} and mac.runs(GUARD) and mac.runs(SENDER), answer)
    need(not (world.folder / "senderhome/withdrawn").exists(), "still withdrawn")
    wait(lambda: world.status()["state"] == "signed-out", world.status())
    before = world.openai.connections
    need(world.renew() == "unavailable" and world.openai.connections == before, "a proof without the owner")
    world.sign_in()
    need(world.renew() == "unavailable", "a proof before the confirmation")
    world.confirm()
    world.prove()
    world.works("after the reactivation")
    mac.restart()
    need(world.status()["state"] == "signed-in", "an ordinary restart lost the sign-in")
    world.prove()
    world.works("after an ordinary restart")


def a_stop_and_a_reactivation_during_a_call(world):
    """No start by hand in between: the reactivated guard itself must end the sign-in."""
    mac, old = world.mac, world.last
    call = world.start("HOLD second stop")

    def guard_gone():
        # The fixture's Worker ends together with the sender, so this is the last moment to ask it.
        wait(lambda: world.openai.named("HOLD second stop")[0]["ended"], "the open call stayed open", 3)
        world.uncertain(call, "HOLD second stop")
    mac.before = {f"bootout {SENDER}": guard_gone}
    need(mac.run("withdraw") == {"done": True, "problems": []} and not mac.before, "the withdrawal")
    need(mac.run("reactivate", 16) == {"done": True, "problems": []}, "the reactivation")
    wait(lambda: world.status()["state"] == "signed-out", world.status())
    wait(lambda: any("refresh-new" in line for line in world.guard.ask("endings")["endings"]), "the session at OpenAI was not ended")
    need(world.renew() == "unavailable", "a proof without the owner")
    world.refused_unsent("after the second stop", "guard-unavailable", proof=old)
    world.sign_in()
    world.confirm()
    world.prove()
    world.works("after the second reactivation")
    need(world.fenced(call), "the uncertain call lost its permit")


def main():
    os.umask(0o022)
    folder = Path(tempfile.mkdtemp(prefix="es-")).resolve()
    results = []
    checks = [whole.first_sign_in_and_the_first_route, withdraw_during_calls, a_restart_does_not_bring_it_back, reactivation_needs_the_time_and_the_owner,
              a_stop_and_a_reactivation_during_a_call]
    try:
        (folder / "build").mkdir()
        helper = whole.build(folder / "build")
        built = subprocess.run(["dotnet", "build", str(HERE / "EmergencyStopChecks"), "--disable-build-servers", "-p:UseSharedCompilation=false", "-v", "quiet"],
                               capture_output=True, text=True, timeout=900)
        need(built.returncode == 0, built.stdout[-600:])
        whole.run(folder / "stop", helper, checks, results)
    finally:
        shutil.rmtree(folder)
    print(f"Emergency stop path: {results.count(True)} passed, {results.count(False)} failed, 0 skipped.")
    return 0 if len(results) == len(checks) and all(results) else 1


if __name__ == "__main__":
    sys.exit(main())
