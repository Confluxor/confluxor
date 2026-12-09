"""Check the installed Git HTTPS client using a private loopback smart HTTP upload-pack advertisement."""
import base64
import hashlib
import http.server
from pathlib import Path
import shutil
import ssl
import subprocess
import tempfile
import threading


def main():
    git, openssl = shutil.which("git"), shutil.which("openssl")
    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp)
        for name in ("localhost", "wrong"):
            subprocess.run([openssl, "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1",
                            "-subj", f"/CN={name}", "-addext", f"subjectAltName=DNS:{name}",
                            "-keyout", root / (name + ".key"), "-out", root / (name + ".crt")],
                           check=True, capture_output=True)
        pub = subprocess.check_output([openssl, "pkey", "-in", root / "localhost.key", "-pubout", "-outform", "DER"])
        pin = "sha256//" + base64.b64encode(hashlib.sha256(pub).digest()).decode()
        env = {"GIT_CONFIG_NOSYSTEM": "1", "GIT_CONFIG_GLOBAL": "/dev/null", "GIT_TERMINAL_PROMPT": "0"}
        repo = root / "fixture.git"
        subprocess.run([git, "init", "-q", "--bare", "--template=", repo], check=True, env=env)
        backend = Path(subprocess.check_output([git, "--exec-path"], text=True).strip()) / "git-http-backend"
        events = []

        class Handler(http.server.BaseHTTPRequestHandler):
            def do_GET(self):
                if self.path != "/fixture.git/info/refs?service=git-upload-pack":
                    self.send_error(404)
                    return
                events.append(self.path)
                result = subprocess.check_output([backend], env=dict(env, GIT_PROJECT_ROOT=str(root),
                    GIT_HTTP_EXPORT_ALL="1", REQUEST_METHOD="GET", PATH_INFO="/fixture.git/info/refs",
                    QUERY_STRING="service=git-upload-pack"))
                headers, body = result.split(b"\r\n\r\n", 1)
                self.send_response(200)
                for line in headers.decode("ascii").split("\r\n"):
                    name, value = line.split(": ", 1)
                    self.send_header(name, value)
                self.end_headers()
                self.wfile.write(body)

            def log_message(self, *args):
                pass

        with http.server.HTTPServer(("127.0.0.1", 0), Handler) as server:
            tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
            tls.minimum_version = ssl.TLSVersion.TLSv1_2
            tls.load_cert_chain(root / "localhost.crt", root / "localhost.key")
            server.socket = tls.wrap_socket(server.socket, server_side=True)
            worker = threading.Thread(target=server.serve_forever, daemon=True)
            worker.start()
            try:
                for case, host, trust, wanted in (
                        ("classical", "localhost", "localhost", pin),
                        ("wrong-pin", "localhost", "localhost", "sha256//" + base64.b64encode(bytes(32)).decode()),
                        ("wrong-name", "127.0.0.1", "localhost", pin),
                        ("wrong-root", "localhost", "wrong", pin)):
                    events.clear()
                    url = f"https://{host}:{server.server_port}/fixture.git"
                    args = [git, "-c", "protocol.version=0", "-c", "http.sslVerify=true",
                            "-c", "http.sslVersion=tlsv1.2", "-c",
                            "http.followRedirects=false", "-c", f"http.sslCAInfo={root / (trust + '.crt')}",
                            "-c", f"http.{url}.pinnedPubkey={wanted}", "ls-remote", "--", url]
                    result = subprocess.run(args, cwd=root, env=env, capture_output=True, timeout=6)
                    assert (result.returncode == 0) == (case == "classical"), (case, result.stderr.decode())
                    assert len(events) == (1 if case == "classical" else 0)
                    print(case, "passed")
            finally:
                server.shutdown()
                worker.join()


if __name__ == "__main__":
    main()
