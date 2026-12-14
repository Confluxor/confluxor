"""Run the stock issuer client against disposable HTTPS peers without changing OS trust."""
from contextlib import ExitStack, contextmanager
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import shutil
import ssl
import subprocess
import sys
import tempfile
import threading


def certificates(root, openssl):
    def run(*arguments):
        subprocess.run([openssl, *arguments], cwd=root, capture_output=True, check=True, timeout=20)

    for name in ("anchor", "other"):
        run("req", "-x509", "-nodes", "-newkey", "rsa:2048", "-days", "2", "-subj", "/CN=Test " + name,
            "-addext", "basicConstraints=critical,CA:TRUE", "-addext", "keyUsage=critical,keyCertSign",
            "-keyout", name + ".key", "-out", name + ".crt")
    (root / "index").touch()
    (root / "serial").write_text("01\n")
    (root / "new").mkdir()
    for name, san in (("valid", "IP:127.0.0.1"), ("wrong-name", "DNS:wrong.invalid"), ("expired", "IP:127.0.0.1")):
        run("req", "-new", "-nodes", "-newkey", "rsa:2048", "-subj", "/CN=issuer", "-keyout", name + ".key",
            "-out", name + ".csr")
        config = root / "ca.conf"
        config.write_text(f"""[ca]
default_ca = fixture
[fixture]
database = index
serial = serial
new_certs_dir = new
certificate = anchor.crt
private_key = anchor.key
default_md = sha256
default_days = 1
policy = subject
x509_extensions = server
unique_subject = no
[subject]
commonName = supplied
[server]
basicConstraints = critical,CA:FALSE
extendedKeyUsage = serverAuth
subjectAltName = {san}
""")
        period = ("-startdate", "20000101000000Z", "-enddate", "20000102000000Z") if name == "expired" else ()
        run("ca", "-batch", "-notext", "-config", str(config), *period, "-in", name + ".csr", "-out", name + ".crt")


@contextmanager
def listener(root, certificate, observed, action, trap=None):
    class Handler(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"

        def log_message(self, *unused):
            pass

        def do_GET(self):
            observed.append((self.command, self.path))
            authority = f"https://127.0.0.1:{self.server.server_port}/realm"
            response = json.dumps({"issuer": authority if action != "wrong-issuer" else authority + "-untrusted",
                                   "authorization_endpoint": authority + "/authorize",
                                   "token_endpoint": authority + "/token",
                                   "code_challenge_methods_supported": ["S256"]}).encode()
            if action == "redirect":
                self.send_response(307)
                self.send_header("Location", f"https://127.0.0.1:{trap}/realm/discovery")
                self.send_header("Content-Length", "0")
                self.end_headers()
            else:
                self.reply(response)

        def do_POST(self):
            size = int(self.headers["Content-Length"])
            observed.append((self.command, self.path))
            if size != 25 or self.rfile.read(size) != b"scoped-synthetic-exchange":
                self.send_error(400)
            else:
                self.reply(b"fixture")

        def reply(self, body):
            self.send_response(200)
            # Keep the response complete before the client disposes its TLS connection.
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

    tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    tls.minimum_version = ssl.TLSVersion.TLSv1_2
    tls.load_cert_chain(root / f"{certificate}.crt", root / f"{certificate}.key")
    with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
        server.socket = tls.wrap_socket(server.socket, server_side=True)
        child = threading.Thread(target=server.serve_forever, daemon=True)
        child.start()
        try:
            yield server.server_port
        finally:
            server.shutdown()
            child.join(timeout=5)
            if child.is_alive():
                raise RuntimeError("Disposable HTTPS peer did not shut down.")


def main():
    if len(sys.argv) != 2 or not Path(sys.argv[1]).is_file():
        raise SystemExit("Expected the built exact fixture assembly.")
    openssl, dotnet = shutil.which("openssl"), shutil.which("dotnet")
    if not openssl or not dotnet:
        return 77
    os.umask(0o077)
    with tempfile.TemporaryDirectory(prefix="scoped-issuer-") as directory, ExitStack() as stack:
        root = Path(directory)
        certificates(root, openssl)
        observations = {name: [] for name in ("correct", "wrong-name", "expired", "wrong-issuer", "redirect", "trap")}
        trap = stack.enter_context(listener(root, "valid", observations["trap"], "trap"))
        ports = [stack.enter_context(listener(root, certificate, observations[name], name, trap))
                 for name, certificate in (("correct", "valid"), ("wrong-name", "wrong-name"), ("expired", "expired"),
                                           ("wrong-issuer", "valid"), ("redirect", "valid"))]
        result = subprocess.run([dotnet, sys.argv[1], str(root / "anchor.crt"), str(root / "other.crt"), *map(str, ports)],
                                capture_output=True, text=True, timeout=45)
        if result.returncode:
            sys.stderr.write(result.stderr)
            return 1
        expected = {key: [] for key in observations}
        expected.update(correct=[("GET", "/realm/discovery"), ("POST", "/realm/token")],
                        **{"wrong-issuer": [("GET", "/realm/discovery")], "redirect": [("GET", "/realm/discovery")]})
        if observations != expected:
            raise RuntimeError(f"Unexpected fixture method/path inventory: {observations!r}")
        print(result.stdout, end="")
    return 0


if __name__ == "__main__":
    sys.exit(main())
