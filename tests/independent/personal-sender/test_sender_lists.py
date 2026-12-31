"""Offline connected sender with a synthetic TLS server on a private Unix socket."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import select
import shutil
import socket
import ssl
import subprocess
import sys
import tempfile

PROJECT = Path(__file__).resolve().parent / "SenderListChecks"
sys.path.insert(0, str(PROJECT))
from certificates import make


def digest(data):
    return hashlib.sha256(data).hexdigest()


def need(condition, detail):
    if not condition:
        raise RuntimeError(detail)


def answer(child):
    need(select.select([child.stdout], [], [], 20)[0], "sender timeout")
    line = child.stdout.readline().strip()
    need(line, "sender stopped")
    return line


def serve(listener, context):
    plain, _ = listener.accept()
    with plain:
        plain.settimeout(12)
        try:
            tls = context.wrap_socket(plain, server_side=True)
        except (ssl.SSLError, ConnectionError):
            return b""
        with tls:
            data = b""
            while b"\r\n\r\n" not in data:
                try:
                    more = tls.recv(4096)
                except (ssl.SSLError, ConnectionError):
                    # A rejected chain can close the socket during the server's first read.
                    return data
                if not more:
                    return data
                data += more
            while not data.endswith(b"example"):
                more = tls.recv(4096)
                if not more:
                    return data
                data += more
            tls.sendall(b"HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK")
            return data


def run(folder, args):
    make(folder, args.openssl)
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    context.load_cert_chain(folder / "chain.pem", folder / "leaf.key")
    lists = folder / "lists"
    lists.mkdir()
    transport = folder / "transport"
    transport.mkdir()
    shutil.copyfile(args.library, transport / "bridge.dylib")
    shutil.copyfile(folder / "root.der", transport / "root.der")
    selection = json.dumps(dict(version=2, librarySha256=args.library_sha256,
                                rootSha256=digest((folder / "root.der").read_bytes()),
                                revocationLists=str(lists))).encode()
    (transport / "selection.json").write_bytes(selection)

    def replace(address, name):
        target = lists / (digest(address.encode()) + ".crl")
        if name is None:
            target.unlink(missing_ok=True)
        else:
            new = target.with_suffix(".crl.new")
            shutil.copyfile(folder / (name + ".der"), new)
            new.replace(target)

    path = str(folder / "socket")
    with socket.socket(socket.AF_UNIX) as listener:
        command = ["dotnet", str(PROJECT / "bin/Debug/net10.0/Confluxor.Workflows.Tests.dll"),
                   "native", str(folder), digest(selection), path]
        with subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True) as child:
            try:
                need(answer(child).endswith("local configuration verified."), "guarded startup check")
                need(answer(child) == "ready", "startup with empty folder")
                passed = 1
                print("PASS startup with empty folder")
                listener.bind(path)
                listener.listen()
                listener.settimeout(15)
                replace("http://example.invalid/root", "base")

                def attempt(name, allowed, extra=None, after_prepare=None):
                    nonlocal passed
                    replace("http://example.invalid/part", name)
                    replace("http://example.invalid/old", extra)
                    print("send", file=child.stdin, flush=True)
                    need(answer(child) == "prepared", "prepare call")
                    if after_prepare:
                        replace("http://example.invalid/part", after_prepare)
                    print("connect", file=child.stdin, flush=True)
                    request = serve(listener, context)
                    result = answer(child)
                    if allowed:
                        need(result == "200" and request.startswith(b"POST /v1/responses ") and
                             request.endswith(b"example"), f"{name}: expected request and 200")
                    else:
                        need(not request and result == "TLS refused", f"{name}: expected TLS refusal without HTTP")
                    passed += 1
                    print("PASS", name or "missing", extra or after_prepare or "")

                attempt("good", True)
                attempt("good", True, "expired")
                attempt("good", True, after_prepare="revoked")
                for name in ("revoked", None, "different", "foreign", "expired"):
                    attempt(name, False)
                attempt("good", True)  # Same process after replacing the expired partition.
                child.stdin.close()
                need(child.wait(timeout=15) == 0, "sender exit")
            finally:
                if child.poll() is None:
                    child.kill()
    return passed


def main():
    parser = argparse.ArgumentParser()
    for name in ("library", "openssl"):
        parser.add_argument("--" + name, required=True, type=Path)
        parser.add_argument("--" + name + "-sha256", required=True)
    args = parser.parse_args()
    need(sys.platform == "darwin" and os.geteuid() != 0, "run as a non-root macOS user")
    for name in ("library", "openssl"):
        need(digest(getattr(args, name).read_bytes()) == getattr(args, name + "_sha256").lower(), name + " pin")
    subprocess.run(["dotnet", "build", str(PROJECT), "--disable-build-servers", "-p:UseSharedCompilation=false"],
                   check=True)
    with tempfile.TemporaryDirectory(dir="/private/tmp") as folder:
        passed = run(Path(folder), args)
    print(f"Native sender lists: {passed} passed, 0 failed, 0 skipped.")


if __name__ == "__main__":
    main()
