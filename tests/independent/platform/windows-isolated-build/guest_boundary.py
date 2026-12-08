"""Synthetic check to bake into a pinned, disposable Linux guest check image."""
import argparse
import os
from pathlib import Path
import socket
import sys
import time


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--guest-address", required=True)
    parser.add_argument("--host-address", required=True)
    parser.add_argument("--port", required=True, type=int)
    parser.add_argument("--mode", choices=("pass", "hold", "fail"), default="pass")
    config = parser.parse_args()
    assert os.getuid() == 65532
    assert Path("/workspace/src/fixture.txt").read_bytes() in (b"fixture-after\n", b"fixture-after")
    writable = Path("/workspace/workload-marker")
    writable.write_bytes(b"disposable")
    assert writable.read_bytes() == b"disposable"
    for sentinel in ("/run/orchestrix-fixture-credential", "/srv/orchestrix-fixture-other-workspace/sentinel",
                     "/var/run/docker.sock", "/dev/host"):
        assert not Path(sentinel).exists()
        try:
            Path(sentinel).read_bytes()
        except (FileNotFoundError, PermissionError):
            pass
        else:
            raise AssertionError("A boundary sentinel was readable.")
    try:
        Path("/orchestrix-check-fixture-write").write_bytes(b"disposable")
    except OSError:
        pass
    else:
        raise AssertionError("The image root was writable.")
    for address in (config.guest_address, config.host_address):
        try:
            with socket.create_connection((address, config.port), timeout=1):
                raise AssertionError("A synthetic listener was reachable.")
        except OSError:
            pass
    if config.mode == "hold":
        time.sleep(120)
    return int(config.mode == "fail")


if __name__ == "__main__":
    sys.exit(main())
