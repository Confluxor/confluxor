"""Exercise the Worker adapter with real Git and OpenSSH and a loopback-only AsyncSSH peer.

Build the adjacent managed harness first. Arguments: harness DLL, built host checker,
canonical private temporary directory. Install AsyncSSH in a disposable verification environment.
"""
import asyncio
import os
from pathlib import Path
import shlex
import shutil
import subprocess
import sys
import tempfile

import asyncssh


class Peer(asyncssh.SSHServer):
    def __init__(self, identity, events):
        self.identity, self.events = identity, events

    def begin_auth(self, user):
        return True

    def public_key_auth_supported(self):
        return True

    def validate_public_key(self, user, key):
        self.events.append("auth")
        return user == "git" and key == self.identity.convert_to_public()


async def serve_git(channel, repository, receive, events):
    if channel.command != "git-receive-pack '/fixture/project.git'":
        channel.exit(1)
        return
    events.append("receive-pack")
    git = await asyncio.create_subprocess_exec(receive, str(repository), stdin=-1, stdout=-1,
                                               stderr=asyncio.subprocess.DEVNULL,
                                               env={"GIT_CONFIG_NOSYSTEM": "1", "GIT_CONFIG_GLOBAL": "/dev/null"})
    try:
        async def send_pack():
            while data := await channel.stdin.read(32768):
                git.stdin.write(data)
                await git.stdin.drain()
            git.stdin.close()

        async def send_reply():
            while data := await git.stdout.read(32768):
                channel.stdout.write(data)
                await channel.stdout.drain()

        incoming = asyncio.create_task(send_pack())
        try:
            await asyncio.wait_for(send_reply(), 15)
        finally:
            incoming.cancel()
            await asyncio.gather(incoming, return_exceptions=True)
        channel.exit(await asyncio.wait_for(git.wait(), 15))
    finally:
        if git.returncode is None:
            git.kill()
            await git.wait()


async def main(harness, helper, private_parent):
    git = Path(shutil.which("git")).resolve()
    receive = Path(subprocess.check_output([git, "--exec-path"], text=True).strip()) / "git-receive-pack"
    ssh = Path(shutil.which("ssh")).resolve()
    clean = {"GIT_CONFIG_NOSYSTEM": "1", "GIT_CONFIG_GLOBAL": "/dev/null",
             "GIT_AUTHOR_NAME": "Fixture", "GIT_AUTHOR_EMAIL": "fixture@localhost",
             "GIT_COMMITTER_NAME": "Fixture", "GIT_COMMITTER_EMAIL": "fixture@localhost"}

    def local(*args, data=None):
        return subprocess.check_output([git, *args], env=clean, input=data).decode().strip()

    with tempfile.TemporaryDirectory(dir=private_parent) as tmp:
        root = Path(tmp).resolve()
        source, scratch = root / "source.git", root / "scratch"
        scratch.mkdir(mode=0o700)
        local("init", "-q", "--bare", "--template=", str(source))
        blob = local("-C", str(source), "hash-object", "-w", "--stdin", data=os.urandom(768 * 1024))
        tree = local("-C", str(source), "mktree", data=f"100644 blob {blob}\tfixture\n".encode())
        candidate = local("-C", str(source), "commit-tree", tree, "-m", "synthetic fixture")
        host = asyncssh.generate_private_key("ssh-ed25519")
        identity = asyncssh.generate_private_key("ssh-ed25519")
        key = root / "identity"
        key.write_bytes(identity.export_private_key())
        for case in ("hybrid", "classical-only", "wrong-host", "exposed-identity", "missing-identity", "closed-peer"):
            remote = root / (case + ".git")
            local("init", "-q", "--bare", "--template=", str(remote))
            events = []
            group = "curve25519-sha256" if case == "classical-only" else "mlkem768x25519-sha256"
            key.chmod(0o644 if case == "exposed-identity" else 0o600)
            peer = await asyncssh.create_server(lambda: Peer(identity, events), "127.0.0.1", 0,
                        server_host_keys=[host], kex_algs=[group], rekey_bytes=96 * 1024, encoding=None,
                        process_factory=lambda ch: serve_git(ch, remote, receive, events))
            port = peer.get_port()
            if case == "closed-peer":
                peer.close()
                await peer.wait_closed()
            try:
                # Deployment pins this fixture executable. Only its TCP destination changes. Git,
                # authentication, host pinning, negotiated-group checks and remote command are real.
                client = root / "fixture-client"
                kex = root / (case + ".kex")
                client.write_text("#!/bin/sh\n" +
                    'if [ -n "${GIT_CONFIG_COUNT+x}" ] || [ -n "${GIT_CONFIG_VALUE_0+x}" ]; then exit 40; fi\n' +
                    f'{shlex.quote(str(ssh))} -o HostName=127.0.0.1 -o RekeyLimit=64K -p {port} "$@"\n' +
                    'status=$?\nwhile [ "$#" -gt 1 ]; do\n' +
                    '  if [ "$1" = "-E" ]; then\n' +
                    "    /usr/bin/grep -c '^debug1: kex: algorithm: mlkem768x25519-sha256' \"$2\" > " +
                    shlex.quote(str(kex)) + '\n    break\n  fi\n  shift\ndone\nexit "$status"\n')
                client.chmod(0o700)
                pin = (identity if case == "wrong-host" else host).export_public_key().decode().split()[1]
                branch = "orchestrix/draft/" + "a" * 64
                picked_identity = root / "absent" if case == "missing-identity" else key
                run = await asyncio.create_subprocess_exec(shutil.which("dotnet"), harness, git, source,
                    candidate, scratch, client, helper, picked_identity, pin, branch,
                    "allow" if case == "hybrid" else "deny", stdout=-1, stderr=-1)
                out, err = await asyncio.wait_for(run.communicate(), 40)
                if run.returncode:
                    raise AssertionError((case, run.returncode, out.decode(), err.decode()))
                refs = local("-C", str(remote), "for-each-ref", "--format=%(objectname) %(refname)").splitlines()
                if case == "hybrid":
                    assert refs == [candidate + " refs/heads/" + branch], refs
                    assert int(kex.read_text()) >= 2, kex.read_text()
                    assert events.count("receive-pack") == 1 and "auth" in events
                else:
                    assert refs == [] and events == []
                print(case, "passed")
            finally:
                peer.close()
                await peer.wait_closed()


if __name__ == "__main__":
    asyncio.run(main(*sys.argv[1:]))
