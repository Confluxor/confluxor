#!/usr/bin/env python3
"""Verify the interactive management CA never becomes issuer trust."""
import argparse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import pty
import ssl
import subprocess
import tempfile
from threading import Thread


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('cli', type=Path)
    args = parser.parse_args()
    cli = args.cli.resolve(strict=True)
    with tempfile.TemporaryDirectory(prefix='confluxor-loopback-login-') as work:
        path = Path(work)
        cert, key = path/'cert.pem', path/'key.pem'
        subprocess.run(['openssl','req','-x509','-newkey','rsa:2048','-nodes','-days','1','-subj','/CN=fixture',
                        '-addext','subjectAltName=IP:127.0.0.1','-keyout',key,'-out',cert],
                       check=True, capture_output=True, timeout=10)
        requests = []

        class Issuer(BaseHTTPRequestHandler):
            def do_GET(self):
                requests.append(self.path)
                # Only detection of trust expansion matters. Never offer a sign-in page.
                self.send_error(404)

            def log_message(self, *unused):
                pass

        context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        context.load_cert_chain(cert, key)
        with ThreadingHTTPServer(('127.0.0.1', 0), Issuer) as server:
            server.socket = context.wrap_socket(server.socket, server_side=True)
            thread = Thread(target=server.serve_forever, daemon=True)
            thread.start()
            try:
                origin = f'https://127.0.0.1:{server.server_port}'
                registration = path/'public-registration.json'
                registration.write_text(json.dumps({
                    'origin':origin+'/', 'issuer':origin+'/', 'discovery':origin+'/discovery',
                    'authorizationEndpoint':origin+'/authorize', 'tokenEndpoint':origin+'/token',
                    'clientId':'fixture', 'redirectUri':'http://127.0.0.1:49151/callback/',
                    'resourceParameter':'audience', 'resource':'fixture', 'scope':'workspace:read',
                }))
                cmd = [cli, '--loopback-ca', cert, 'login', registration]
                assert subprocess.run(cmd, input='', capture_output=True, text=True, timeout=10).returncode == 2
                print('PASS interactive loopback CLI disallows redirected input')
                master, terminal = pty.openpty()
                try:
                    with subprocess.Popen(cmd, stdin=terminal, stdout=terminal, stderr=terminal) as process:
                        assert process.wait(timeout=23) == 2
                finally:
                    os.close(terminal)
                    os.close(master)
                assert requests == [], 'Client used its loopback management anchor for issuer HTTPS'
                print('PASS interactive loopback management CA does not trust the issuer')
            finally:
                server.shutdown()
                thread.join()


if __name__ == '__main__':
    main()
